using System.Net;
using System.Net.Http.Json;
using ERP.DbMigrator;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Dtos;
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
        var code = $"E{Guid.NewGuid():N}"[..12].ToUpperInvariant();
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

        var year = Random.Shared.Next(2050, 2085);
        var employee = await CreateEmployeeAsync(admin, year, "Empleado idempotente");
        var periodResponse = await admin.PostAsJsonAsync("/api/v1/accounting/periods", new { year, month = 3 }, Ct);
        Assert.Equal(HttpStatusCode.Created, periodResponse.StatusCode);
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

        var closedYear = year + 1;
        var closedPeriodResponse = await admin.PostAsJsonAsync("/api/v1/accounting/periods", new { year = closedYear, month = 4 }, Ct);
        Assert.Equal(HttpStatusCode.Created, closedPeriodResponse.StatusCode);
        var closedPeriod = (await closedPeriodResponse.Content.ReadFromJsonAsync<AccountingPeriodResponse>(cancellationToken: Ct))!;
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
        var code = $"E{Guid.NewGuid():N}"[..12].ToUpperInvariant();
        var response = await admin.PostAsJsonAsync("/api/v1/payroll/employees",
            new SavePayrollEmployeeRequest(code, name, "Analista", new DateOnly(year, 1, 1), null, 1000m), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PayrollEmployeeResponse>(cancellationToken: Ct))!;
    }
}
