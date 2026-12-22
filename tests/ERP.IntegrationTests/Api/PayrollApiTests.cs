using System.Net;
using System.Net.Http.Json;
using ERP.DbMigrator;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Platform.Controllers;
using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Models;

namespace ERP.IntegrationTests.Api;

[Collection(PostgresCollection.Name)]
public sealed class PayrollApiTests(PostgresFixture db) : IAsyncLifetime
{
    private readonly ErpApiFactory _api = new(db);
    private CancellationToken Ct => TestContext.Current.CancellationToken;
    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public ValueTask DisposeAsync() => _api.DisposeAsync();

    [Fact]
    public async Task Generar_rol_preliminar_no_crea_asiento_y_a_isla_por_empresa()
    {
        var admin = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var code = CreateValidCedula();
        var employeeResponse = await admin.PostAsJsonAsync("/api/v1/payroll/employees",
            new SavePayrollEmployeeRequest(code, "Empleado de prueba", "Analista", new DateOnly(2099, 1, 1), null, 1200m), Ct);
        Assert.Equal(HttpStatusCode.Created, employeeResponse.StatusCode);
        var employee = (await employeeResponse.Content.ReadFromJsonAsync<PayrollEmployeeResponse>(cancellationToken: Ct))!;

        var concepts = await admin.GetFromJsonAsync<List<PayrollConceptResponse>>("/api/v1/payroll/concepts", Ct);
        var baseSalary = concepts!.SingleOrDefault(x => x.Code == "BASE_SALARY");
        var saveBase = new SavePayrollConceptRequest("BASE_SALARY", "Sueldo mensual", PayrollConceptKind.Income, "5.1.01", "2.1.01");
        var conceptResponse = baseSalary is null
            ? await admin.PostAsJsonAsync("/api/v1/payroll/concepts", saveBase, Ct)
            : await admin.PutAsJsonAsync($"/api/v1/payroll/concepts/{baseSalary.Id}", saveBase, Ct);
        Assert.True(conceptResponse.IsSuccessStatusCode, await conceptResponse.Content.ReadAsStringAsync(Ct));

        var deductionResponse = await admin.PostAsJsonAsync("/api/v1/payroll/concepts",
            new SavePayrollConceptRequest($"DED_{Guid.NewGuid():N}"[..14], "Descuento de prueba", PayrollConceptKind.Deduction, "2.1.02", "2.1.03"), Ct);
        Assert.Equal(HttpStatusCode.Created, deductionResponse.StatusCode);
        var deduction = (await deductionResponse.Content.ReadFromJsonAsync<PayrollConceptResponse>(cancellationToken: Ct))!;
        var parameter = new SavePayrollParameterVersionRequest(PayrollCalculationMode.SalaryPercentage, .1m, null,
            new DateOnly(2099, 1, 1), new DateOnly(2099, 1, 31), "Parámetro de prueba, no normativo", new DateOnly(2098, 12, 1));
        var parameterResponse = await admin.PostAsJsonAsync($"/api/v1/payroll/concepts/{deduction.Id}/parameters", parameter, Ct);
        Assert.Equal(HttpStatusCode.Created, parameterResponse.StatusCode);
        var noveltyResponse = await admin.PostAsJsonAsync("/api/v1/payroll/novelties",
            new CreatePayrollNoveltyRequest(employee.Id, deduction.Id, 2099, 1, 1m, null, "soporte-prueba-2099-01"), Ct);
        Assert.Equal(HttpStatusCode.Created, noveltyResponse.StatusCode);

        var generated = await admin.PostAsJsonAsync("/api/v1/payroll/runs/generate",
            new GeneratePayrollRunRequest(2099, 1, new DateOnly(2099, 1, 31)), Ct);
        Assert.True(generated.StatusCode == HttpStatusCode.OK, await generated.Content.ReadAsStringAsync(Ct));
        var run = (await generated.Content.ReadFromJsonAsync<PayrollRunResponse>(cancellationToken: Ct))!;
        Assert.Equal(PayrollRunStatus.Draft, run.Status);
        Assert.Null(run.JournalEntryId);
        var slip = Assert.Single(run.Employees, x => x.EmployeeId == employee.Id);
        Assert.Equal(120m, slip.DeductionTotal);
        Assert.Equal(1080m, slip.NetPay);
        Assert.Equal(employee.Id, slip.EmployeeId);

        var foreign = _api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var foreignEmployees = await foreign.GetFromJsonAsync<List<PayrollEmployeeResponse>>("/api/v1/payroll/employees", Ct);
        Assert.DoesNotContain(foreignEmployees!, x => x.Id == employee.Id);
        Assert.DoesNotContain(foreignEmployees!, x => x.Identification == code);
    }

    [Fact]
    public async Task Usuario_sin_permiso_no_consulta_datos_personales_de_nomina()
    {
        var readOnly = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);
        var response = await readOnly.GetAsync("/api/v1/payroll/employees", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Versiones_laborales_exigen_fuente_y_vigencias_no_traslapadas()
    {
        var admin = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var conceptResponse = await admin.PostAsJsonAsync("/api/v1/payroll/concepts",
            new SavePayrollConceptRequest($"RATE_{Guid.NewGuid():N}"[..14], "Provisión configurable", PayrollConceptKind.Provision, "5.1.02", "2.1.02"), Ct);
        Assert.Equal(HttpStatusCode.Created, conceptResponse.StatusCode);
        var concept = (await conceptResponse.Content.ReadFromJsonAsync<PayrollConceptResponse>(cancellationToken: Ct))!;
        var valid = new SavePayrollParameterVersionRequest(PayrollCalculationMode.SalaryPercentage, .1m, 200m,
            new DateOnly(2098, 1, 1), new DateOnly(2098, 12, 31), "Parámetro de prueba documentado", new DateOnly(2097, 12, 1));
        var created = await admin.PostAsJsonAsync($"/api/v1/payroll/concepts/{concept.Id}/parameters", valid, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var overlap = await admin.PostAsJsonAsync($"/api/v1/payroll/concepts/{concept.Id}/parameters", valid, Ct);
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        var missingSource = valid with { Source = " " };
        var invalid = await admin.PostAsJsonAsync($"/api/v1/payroll/concepts/{concept.Id}/parameters", missingSource, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Contabilizar_es_explicito_idempotente_y_respeta_periodo_cerrado()
    {
        var admin = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var debit = await CreateAccountAsync(admin);
        var credit = await CreateAccountAsync(admin);
        var concepts = await admin.GetFromJsonAsync<List<PayrollConceptResponse>>("/api/v1/payroll/concepts", Ct);
        var baseSalary = concepts!.SingleOrDefault(x => x.Code == "BASE_SALARY");
        var saveBase = new SavePayrollConceptRequest("BASE_SALARY", "Sueldo mensual", PayrollConceptKind.Income, debit.Code, credit.Code);
        var conceptResult = baseSalary is null
            ? await admin.PostAsJsonAsync("/api/v1/payroll/concepts", saveBase, Ct)
            : await admin.PutAsJsonAsync($"/api/v1/payroll/concepts/{baseSalary.Id}", saveBase, Ct);
        Assert.True(conceptResult.IsSuccessStatusCode, await conceptResult.Content.ReadAsStringAsync(Ct));

        var year = await OpenFreePeriodAsync(admin, 3);
        var employee = await CreateEmployeeAsync(admin, year, "Empleado idempotente");
        var runResponse = await admin.PostAsJsonAsync("/api/v1/payroll/runs/generate",
            new GeneratePayrollRunRequest(year, 3, new DateOnly(year, 3, 31)), Ct);
        Assert.Equal(HttpStatusCode.OK, runResponse.StatusCode);
        var run = (await runResponse.Content.ReadFromJsonAsync<PayrollRunResponse>(cancellationToken: Ct))!;
        Assert.Null(run.JournalEntryId);

        var postedResponse = await admin.PostAsync($"/api/v1/payroll/runs/{run.Id}/post", null, Ct);
        Assert.True(postedResponse.StatusCode == HttpStatusCode.OK, await postedResponse.Content.ReadAsStringAsync(Ct));
        var posted = (await postedResponse.Content.ReadFromJsonAsync<PayrollRunResponse>(cancellationToken: Ct))!;
        Assert.Equal(PayrollRunStatus.Posted, posted.Status);
        Assert.NotNull(posted.JournalEntryId);
        var retryResponse = await admin.PostAsync($"/api/v1/payroll/runs/{run.Id}/post", null, Ct);
        Assert.Equal(HttpStatusCode.OK, retryResponse.StatusCode);
        var retry = (await retryResponse.Content.ReadFromJsonAsync<PayrollRunResponse>(cancellationToken: Ct))!;
        Assert.Equal(posted.JournalEntryId, retry.JournalEntryId);

        var closedPeriod = await CreateFreePeriodAsync(admin, 4);
        var closedYear = closedPeriod.StartDate.Year;
        var close = await admin.PostAsJsonAsync($"/api/v1/accounting/periods/{closedPeriod.Id}/close", new { reason = "Prueba de nómina" }, Ct);
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);

        await CreateEmployeeAsync(admin, closedYear, "Empleado periodo cerrado");
        var closedRunResponse = await admin.PostAsJsonAsync("/api/v1/payroll/runs/generate",
            new GeneratePayrollRunRequest(closedYear, 4, new DateOnly(closedYear, 4, 30)), Ct);
        Assert.Equal(HttpStatusCode.OK, closedRunResponse.StatusCode);
        var closedRun = (await closedRunResponse.Content.ReadFromJsonAsync<PayrollRunResponse>(cancellationToken: Ct))!;
        var rejected = await admin.PostAsync($"/api/v1/payroll/runs/{closedRun.Id}/post", null, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        var stillDraft = await admin.GetFromJsonAsync<PayrollRunResponse>($"/api/v1/payroll/runs/{closedRun.Id}", Ct);
        Assert.Equal(PayrollRunStatus.Draft, stillDraft!.Status);
        Assert.Null(stillDraft.JournalEntryId);
        Assert.NotEqual(Guid.Empty, employee.Id);
    }

    [Fact]
    public async Task Ciclo_completo_actualiza_corrige_y_consulta_obligaciones_y_movimientos()
    {
        var admin = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var expense = await CreateAccountAsync(admin);
        var payable = await CreateAccountAsync(admin);
        var withholding = await CreateAccountAsync(admin);
        await ConfigureBaseSalaryAsync(admin, expense.Code, payable.Code);
        const int month = 6;
        // Otras pruebas abren períodos al azar en los mismos años: se reserva uno libre antes de usar el año.
        var year = await OpenFreePeriodAsync(admin, month);
        var accountingDate = new DateOnly(year, month, 30);

        // Empleados: alta, actualización, duplicado, inactivación y reactivación bloqueada por fecha de salida.
        var employee = await CreateEmployeeAsync(admin, year, "Empleado ciclo");
        var update = new SavePayrollEmployeeRequest(employee.Identification, "Empleado ciclo actualizado", "Contador",
            new DateOnly(year, 1, 1), null, 1000m);
        var updated = await admin.PutAsJsonAsync($"/api/v1/payroll/employees/{employee.Id}", update, Ct);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("Contador", (await updated.Content.ReadFromJsonAsync<PayrollEmployeeResponse>(cancellationToken: Ct))!.Position);
        var duplicate = await admin.PostAsJsonAsync("/api/v1/payroll/employees", update, Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var missing = await admin.PutAsJsonAsync($"/api/v1/payroll/employees/{Guid.NewGuid()}", update, Ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var inactive = await CreateEmployeeAsync(admin, year, "Empleado inactivo");
        var deactivated = await admin.PatchAsJsonAsync($"/api/v1/payroll/employees/{inactive.Id}/status",
            new SetPayrollEmployeeStatusRequest(false), Ct);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        Assert.Equal(PayrollEmployeeStatus.Inactive,
            (await deactivated.Content.ReadFromJsonAsync<PayrollEmployeeResponse>(cancellationToken: Ct))!.Status);
        var terminatedResponse = await admin.PostAsJsonAsync("/api/v1/payroll/employees",
            new SavePayrollEmployeeRequest(CreateValidCedula(), "Empleado retirado", "Analista",
                new DateOnly(year, 1, 1), new DateOnly(year, 1, 31), 900m), Ct);
        var terminated = (await terminatedResponse.Content.ReadFromJsonAsync<PayrollEmployeeResponse>(cancellationToken: Ct))!;
        var reactivate = await admin.PatchAsJsonAsync($"/api/v1/payroll/employees/{terminated.Id}/status",
            new SetPayrollEmployeeStatusRequest(true), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reactivate.StatusCode);

        // Conceptos y parámetros versionados.
        var overtime = await CreateConceptAsync(admin, "HE", PayrollConceptKind.Income, expense.Code, payable.Code);
        var deduction = await CreateConceptAsync(admin, "DF", PayrollConceptKind.Deduction, payable.Code, withholding.Code);
        var provision = await CreateConceptAsync(admin, "PR", PayrollConceptKind.Provision, expense.Code, withholding.Code);
        var repeatedCode = await admin.PostAsJsonAsync("/api/v1/payroll/concepts",
            new SavePayrollConceptRequest(overtime.Code, "Repetido", PayrollConceptKind.Income, expense.Code, payable.Code), Ct);
        Assert.Equal(HttpStatusCode.Conflict, repeatedCode.StatusCode);
        var kindChange = await admin.PutAsJsonAsync($"/api/v1/payroll/concepts/{overtime.Id}",
            new SavePayrollConceptRequest(overtime.Code, "Otro tipo", PayrollConceptKind.Deduction, expense.Code, payable.Code), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, kindChange.StatusCode);

        var from = new DateOnly(year, 1, 1);
        await AddParameterAsync(admin, overtime.Id, PayrollCalculationMode.QuantityRate, 5m, null, from);
        await AddParameterAsync(admin, deduction.Id, PayrollCalculationMode.FixedMonthly, 30m, null, from);
        await AddParameterAsync(admin, provision.Id, PayrollCalculationMode.GrossIncomePercentage, .5m, 100m, from);
        var parameters = await admin.GetFromJsonAsync<List<PayrollParameterVersionResponse>>(
            $"/api/v1/payroll/concepts/{provision.Id}/parameters", Ct);
        Assert.Equal(100m, Assert.Single(parameters!).CapAmount);

        // Novedades del período.
        await CreateNoveltyAsync(admin, employee.Id, overtime.Id, year, month, 10m);
        await CreateNoveltyAsync(admin, employee.Id, deduction.Id, year, month, 1m);
        await CreateNoveltyAsync(admin, employee.Id, provision.Id, year, month, 1m);
        var novelties = await admin.GetFromJsonAsync<List<PayrollNoveltyResponse>>(
            $"/api/v1/payroll/novelties?year={year}&month={month}", Ct);
        Assert.Equal(3, novelties!.Count(x => x.EmployeeId == employee.Id));

        // Rol preliminar, contabilización y bloqueo del período (abierto al inicio de la prueba).
        var generated = await admin.PostAsJsonAsync("/api/v1/payroll/runs/generate",
            new GeneratePayrollRunRequest(year, month, accountingDate), Ct);
        Assert.True(generated.IsSuccessStatusCode, await generated.Content.ReadAsStringAsync(Ct));
        var run = (await generated.Content.ReadFromJsonAsync<PayrollRunResponse>(cancellationToken: Ct))!;
        var slip = Assert.Single(run.Employees, x => x.EmployeeId == employee.Id);
        Assert.Equal(1050m, slip.IncomeTotal);
        Assert.Equal(30m, slip.DeductionTotal);
        Assert.Equal(100m, slip.ProvisionTotal);
        Assert.Equal(1020m, slip.NetPay);
        Assert.DoesNotContain(run.Employees, x => x.EmployeeId == inactive.Id || x.EmployeeId == terminated.Id);

        var postedResponse = await admin.PostAsync($"/api/v1/payroll/runs/{run.Id}/post", null, Ct);
        Assert.True(postedResponse.IsSuccessStatusCode, await postedResponse.Content.ReadAsStringAsync(Ct));
        var lateNovelty = await admin.PostAsJsonAsync("/api/v1/payroll/novelties",
            new CreatePayrollNoveltyRequest(employee.Id, deduction.Id, year, month, 1m, 5m, "soporte-tardio"), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, lateNovelty.StatusCode);
        var regenerate = await admin.PostAsJsonAsync("/api/v1/payroll/runs/generate",
            new GeneratePayrollRunRequest(year, month, accountingDate), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, regenerate.StatusCode);

        // Corrección enlazada.
        var deductionLine = Assert.Single(slip.Lines, x => x.Kind == PayrollConceptKind.Deduction);
        var empty = await admin.PostAsJsonAsync($"/api/v1/payroll/runs/{run.Id}/corrections",
            new CreatePayrollCorrectionRequest(accountingDate, []), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        var unknownLine = await admin.PostAsJsonAsync($"/api/v1/payroll/runs/{run.Id}/corrections",
            new CreatePayrollCorrectionRequest(accountingDate, [new PayrollCorrectionAmountRequest(Guid.NewGuid(), 40m)]), Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknownLine.StatusCode);
        var correctionRequest = new CreatePayrollCorrectionRequest(accountingDate,
            [new PayrollCorrectionAmountRequest(deductionLine.Id, 40m)]);
        var correctionResponse = await admin.PostAsJsonAsync($"/api/v1/payroll/runs/{run.Id}/corrections", correctionRequest, Ct);
        Assert.Equal(HttpStatusCode.Created, correctionResponse.StatusCode);
        var correction = (await correctionResponse.Content.ReadFromJsonAsync<PayrollRunResponse>(cancellationToken: Ct))!;
        Assert.Equal(run.Id, correction.CorrectsRunId);
        Assert.Equal(PayrollRunStatus.Draft, correction.Status);
        var secondCorrection = await admin.PostAsJsonAsync($"/api/v1/payroll/runs/{run.Id}/corrections", correctionRequest, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, secondCorrection.StatusCode);

        var correctionPosted = await admin.PostAsync($"/api/v1/payroll/runs/{correction.Id}/post", null, Ct);
        Assert.True(correctionPosted.IsSuccessStatusCode, await correctionPosted.Content.ReadAsStringAsync(Ct));
        Assert.Equal(PayrollRunStatus.Posted,
            (await correctionPosted.Content.ReadFromJsonAsync<PayrollRunResponse>(cancellationToken: Ct))!.Status);
        var original = await admin.GetFromJsonAsync<PayrollRunResponse>($"/api/v1/payroll/runs/{run.Id}", Ct);
        Assert.Equal(PayrollRunStatus.Corrected, original!.Status);
        Assert.NotNull(original.ReversalJournalEntryId);

        // Consultas.
        var runs = await admin.GetFromJsonAsync<List<PayrollRunResponse>>($"/api/v1/payroll/runs?year={year}&month={month}", Ct);
        Assert.Contains(runs!, x => x.Id == run.Id);
        Assert.Contains(runs!, x => x.Id == correction.Id);
        var obligations = await admin.GetFromJsonAsync<List<PayrollObligationResponse>>(
            $"/api/v1/payroll/obligations?year={year}&month={month}", Ct);
        var obligation = Assert.Single(obligations!, x => x.EmployeeId == employee.Id);
        Assert.Equal(correction.Id, obligation.PayrollRunId);
        Assert.Equal(1010m, obligation.AmountDue);
        var movements = await admin.GetFromJsonAsync<List<PayrollLineResponse>>(
            $"/api/v1/payroll/employees/{employee.Id}/movements?year={year}&month={month}", Ct);
        Assert.Equal(8, movements!.Count);
        Assert.All(movements, x => Assert.Equal(employee.Id, x.EmployeeId));
    }

    [Fact]
    public async Task Descuento_porcentual_incluye_horas_extra_aunque_se_registre_antes()
    {
        var admin = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var expense = await CreateAccountAsync(admin);
        var payable = await CreateAccountAsync(admin);
        var withholding = await CreateAccountAsync(admin);
        await ConfigureBaseSalaryAsync(admin, expense.Code, payable.Code);
        // Años 2075-2083: ninguna prueba los usa con fecha fija, así no se comparte un período por azar.
        var year = Random.Shared.Next(2075, 2084);
        const int month = 8;
        var from = new DateOnly(year, 1, 1);
        var employee = await CreateEmployeeAsync(admin, year, "Empleado con horas extra");
        var overtime = await CreateConceptAsync(admin, "HX", PayrollConceptKind.Income, expense.Code, payable.Code);
        var social = await CreateConceptAsync(admin, "AP", PayrollConceptKind.Deduction, payable.Code, withholding.Code);
        await AddParameterAsync(admin, overtime.Id, PayrollCalculationMode.QuantityRate, 10m, null, from);
        await AddParameterAsync(admin, social.Id, PayrollCalculationMode.GrossIncomePercentage, .1m, null, from);

        // El descuento se registra antes que la hora extra; el cálculo no debe depender de ese orden.
        await CreateNoveltyAsync(admin, employee.Id, social.Id, year, month, 1m);
        await CreateNoveltyAsync(admin, employee.Id, overtime.Id, year, month, 5m);

        var generated = await admin.PostAsJsonAsync("/api/v1/payroll/runs/generate",
            new GeneratePayrollRunRequest(year, month, new DateOnly(year, month, 31)), Ct);
        Assert.True(generated.IsSuccessStatusCode, await generated.Content.ReadAsStringAsync(Ct));
        var run = (await generated.Content.ReadFromJsonAsync<PayrollRunResponse>(cancellationToken: Ct))!;
        var slip = Assert.Single(run.Employees, x => x.EmployeeId == employee.Id);
        Assert.Equal(1050m, slip.IncomeTotal);
        Assert.Equal(105m, slip.DeductionTotal);
        Assert.Equal(945m, slip.NetPay);
    }

    [Fact]
    public async Task Tipos_de_nomina_se_envian_como_texto_para_el_escritorio()
    {
        var admin = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var expense = await CreateAccountAsync(admin);
        var payable = await CreateAccountAsync(admin);
        var concept = await CreateConceptAsync(admin, "TX", PayrollConceptKind.Deduction, expense.Code, payable.Code);
        await AddParameterAsync(admin, concept.Id, PayrollCalculationMode.FixedMonthly, 10m, null, new DateOnly(2090, 1, 1));
        await CreateEmployeeAsync(admin, 2090, "Empleado formato texto");

        var concepts = await admin.GetStringAsync("/api/v1/payroll/concepts", Ct);
        var parameters = await admin.GetStringAsync($"/api/v1/payroll/concepts/{concept.Id}/parameters", Ct);
        var employees = await admin.GetStringAsync("/api/v1/payroll/employees", Ct);

        Assert.Contains("\"kind\":\"Deduction\"", concepts, StringComparison.Ordinal);
        Assert.Contains("\"mode\":\"FixedMonthly\"", parameters, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"Active\"", employees, StringComparison.Ordinal);
    }

    private async Task ConfigureBaseSalaryAsync(HttpClient admin, string debit, string credit)
    {
        var concepts = await admin.GetFromJsonAsync<List<PayrollConceptResponse>>("/api/v1/payroll/concepts", Ct);
        var baseSalary = concepts!.SingleOrDefault(x => x.Code == "BASE_SALARY");
        var saveBase = new SavePayrollConceptRequest("BASE_SALARY", "Sueldo mensual", PayrollConceptKind.Income, debit, credit);
        var result = baseSalary is null
            ? await admin.PostAsJsonAsync("/api/v1/payroll/concepts", saveBase, Ct)
            : await admin.PutAsJsonAsync($"/api/v1/payroll/concepts/{baseSalary.Id}", saveBase, Ct);
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync(Ct));
    }

    private async Task<PayrollConceptResponse> CreateConceptAsync(HttpClient admin, string prefix, PayrollConceptKind kind,
        string debit, string credit)
    {
        var response = await admin.PostAsJsonAsync("/api/v1/payroll/concepts",
            new SavePayrollConceptRequest($"{prefix}_{Guid.NewGuid():N}"[..14], $"Concepto {prefix}", kind, debit, credit), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PayrollConceptResponse>(cancellationToken: Ct))!;
    }

    private async Task AddParameterAsync(HttpClient admin, Guid conceptId, PayrollCalculationMode mode, decimal value,
        decimal? cap, DateOnly from)
    {
        var response = await admin.PostAsJsonAsync($"/api/v1/payroll/concepts/{conceptId}/parameters",
            new SavePayrollParameterVersionRequest(mode, value, cap, from, null, "Parámetro de prueba, no normativo",
                from.AddDays(-1)), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task CreateNoveltyAsync(HttpClient admin, Guid employeeId, Guid conceptId, int year, int month, decimal quantity)
    {
        var response = await admin.PostAsJsonAsync("/api/v1/payroll/novelties",
            new CreatePayrollNoveltyRequest(employeeId, conceptId, year, month, quantity, null, $"soporte-{year}-{month}"), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task<AccountResponse> CreateAccountAsync(HttpClient admin)
    {
        var code = $"P{Guid.NewGuid():N}"[..12].ToUpperInvariant();
        var response = await admin.PostAsJsonAsync("/api/v1/accounts",
            new SaveAccountRequest(code, "Cuenta de nómina de prueba", "Asset", "Debit", null, true), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountResponse>(cancellationToken: Ct))!;
    }

    private async Task<PayrollEmployeeResponse> CreateEmployeeAsync(HttpClient admin, int year, string name)
    {
        var code = CreateValidCedula();
        var response = await admin.PostAsJsonAsync("/api/v1/payroll/employees",
            new SavePayrollEmployeeRequest(code, name, "Analista", new DateOnly(year, 1, 1), null, 1000m), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PayrollEmployeeResponse>(cancellationToken: Ct))!;
    }

    private static string CreateValidCedula()
    {
        var body = $"17{Random.Shared.Next(0, 6)}{Random.Shared.Next(0, 1_000_000):D6}";
        var sum = 0;
        for (var index = 0; index < body.Length; index++)
        {
            var value = (body[index] - '0') * (index % 2 == 0 ? 2 : 1);
            sum += value > 9 ? value - 9 : value;
        }

        return body + ((10 - sum % 10) % 10).ToString();
    }

    /// <summary>Abre el período <paramref name="month"/> de un año libre; reintenta si otra prueba ya lo creó.</summary>
    private async Task<int> OpenFreePeriodAsync(HttpClient client, int month) =>
        (await CreateFreePeriodAsync(client, month)).StartDate.Year;

    /// <summary>Crea el período <paramref name="month"/> de un año libre y lo devuelve; reintenta si otra prueba ya lo creó.</summary>
    private async Task<AccountingPeriodResponse> CreateFreePeriodAsync(HttpClient client, int month)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            // Años 2052-2062: libres de las fechas fijas de otras pruebas (por ejemplo, junio de 2089 en Inventario).
            var year = Random.Shared.Next(2052, 2063);
            using var response = await client.PostAsJsonAsync("/api/v1/accounting/periods", new { year, month }, Ct);
            if (response.StatusCode == HttpStatusCode.Created)
            {
                return (await response.Content.ReadFromJsonAsync<AccountingPeriodResponse>(cancellationToken: Ct))!;
            }

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }

        throw new InvalidOperationException("No se encontró un año libre para el período de nómina.");
    }
}
