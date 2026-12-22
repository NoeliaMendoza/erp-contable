using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Platform.Data;
using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Platform.Services;

/// <summary>Casos de uso de nómina. Los cálculos no contabilizan; el asiento es una acción explícita.</summary>
public sealed class PayrollService(
    PlatformDbContext db,
    ITenantContext tenant,
    TimeProvider clock,
    SharedTenantTransactionContext shared,
    IAccountingPostingService accounting)
{
    public Task<IReadOnlyList<PayrollEmployeeResponse>> ListEmployeesAsync(CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<PayrollEmployeeResponse>>(async token =>
            await db.PayrollEmployees.AsNoTracking().OrderBy(x => x.FullName)
                .Select(x => new PayrollEmployeeResponse(x.Id, x.Identification, x.FullName, x.Position, x.HireDate,
                    x.TerminationDate, x.MonthlySalary, x.Status)).ToListAsync(token), ct);

    public async Task<PayrollEmployeeResponse> SaveEmployeeAsync(Guid? id, SavePayrollEmployeeRequest request, CancellationToken ct)
    {
        return await db.InTenantTransactionAsync(async token =>
        {
            var tenantId = tenant.RequireTenantId();
            PayrollEmployee entity;
            if (id.HasValue)
            {
                entity = await db.PayrollEmployees.SingleOrDefaultAsync(x => x.Id == id.Value, token)
                    ?? throw new NotFoundException("Empleado", id.Value);
                entity.Update(request.Identification, request.FullName, request.Position, request.HireDate,
                    request.TerminationDate, request.MonthlySalary);
            }
            else
            {
                entity = PayrollEmployee.Create(tenantId, request.Identification, request.FullName, request.Position,
                    request.HireDate, request.TerminationDate, request.MonthlySalary, clock.GetUtcNow(), tenant.UserId);
                db.PayrollEmployees.Add(entity);
            }
            if (await db.PayrollEmployees.AnyAsync(x => x.Id != entity.Id && x.Identification == entity.Identification, token))
                throw new ConflictException("payroll_employee_identification_exists", "Ya existe un empleado con esa identificación en la empresa.");
            await db.SaveChangesAsync(token);
            return EmployeeResponse(entity);
        }, ct);
    }

    public Task<PayrollEmployeeResponse> SetEmployeeStatusAsync(Guid id, bool isActive, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var employee = await db.PayrollEmployees.SingleOrDefaultAsync(x => x.Id == id, token)
                ?? throw new NotFoundException("Empleado", id);
            employee.SetActive(isActive);
            await db.SaveChangesAsync(token);
            return EmployeeResponse(employee);
        }, ct);

    public Task<IReadOnlyList<PayrollConceptResponse>> ListConceptsAsync(CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<PayrollConceptResponse>>(async token =>
            await db.PayrollConcepts.AsNoTracking().OrderBy(x => x.Code)
                .Select(x => new PayrollConceptResponse(x.Id, x.Code, x.Name, x.Kind, x.DebitAccountCode,
                    x.CreditAccountCode, x.IsActive)).ToListAsync(token), ct);

    public async Task<PayrollConceptResponse> SaveConceptAsync(Guid? id, SavePayrollConceptRequest request, CancellationToken ct)
    {
        return await db.InTenantTransactionAsync(async token =>
        {
            PayrollConcept entity;
            if (id.HasValue)
            {
                entity = await db.PayrollConcepts.SingleOrDefaultAsync(x => x.Id == id.Value, token)
                    ?? throw new NotFoundException("Concepto", id.Value);
                if (entity.Kind != request.Kind) throw new DomainException("payroll_concept_kind_immutable", "No se puede cambiar el tipo de un concepto; cree otro para conservar la trazabilidad.");
                entity.Update(request.Name, request.DebitAccountCode, request.CreditAccountCode);
            }
            else
            {
                entity = PayrollConcept.Create(tenant.RequireTenantId(), request.Code, request.Name, request.Kind,
                    request.DebitAccountCode, request.CreditAccountCode, clock.GetUtcNow(), tenant.UserId);
                db.PayrollConcepts.Add(entity);
            }
            if (await db.PayrollConcepts.AnyAsync(x => x.Id != entity.Id && x.Code == entity.Code, token))
                throw new ConflictException("payroll_concept_code_exists", "Ya existe un concepto con ese código en la empresa.");
            await db.SaveChangesAsync(token);
            return ConceptResponse(entity);
        }, ct);
    }

    public async Task<PayrollParameterVersionResponse> AddParameterVersionAsync(Guid conceptId, SavePayrollParameterVersionRequest request, CancellationToken ct)
    {
        return await db.InTenantTransactionAsync(async token =>
        {
            var concept = await db.PayrollConcepts.SingleOrDefaultAsync(x => x.Id == conceptId && x.IsActive, token)
                ?? throw new NotFoundException("Concepto", conceptId);
            var versions = await db.PayrollParameterVersions.Where(x => x.ConceptId == conceptId).ToListAsync(token);
            var version = PayrollParameterVersion.Create(tenant.RequireTenantId(), conceptId,
                versions.Count == 0 ? 1 : versions.Max(x => x.Version) + 1, request.Mode, request.Value,
                request.CapAmount, request.EffectiveFrom, request.EffectiveTo, request.Source, request.SourceDate,
                clock.GetUtcNow(), tenant.UserId);
            if (versions.Any(x => Overlaps(x.EffectiveFrom, x.EffectiveTo, version.EffectiveFrom, version.EffectiveTo)))
                throw new ConflictException("payroll_parameter_overlap", "La vigencia se cruza con otra versión del concepto.");
            db.PayrollParameterVersions.Add(version);
            await db.SaveChangesAsync(token);
            return new PayrollParameterVersionResponse(version.Id, version.ConceptId, version.Version, version.Mode,
                version.Value, version.CapAmount, version.EffectiveFrom, version.EffectiveTo, version.Source, version.SourceDate);
        }, ct);
    }

    public Task<IReadOnlyList<PayrollParameterVersionResponse>> ListParameterVersionsAsync(Guid conceptId, CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<PayrollParameterVersionResponse>>(async token =>
            await db.PayrollParameterVersions.AsNoTracking().Where(x => x.ConceptId == conceptId).OrderBy(x => x.Version)
                .Select(x => new PayrollParameterVersionResponse(x.Id, x.ConceptId, x.Version, x.Mode, x.Value,
                    x.CapAmount, x.EffectiveFrom, x.EffectiveTo, x.Source, x.SourceDate)).ToListAsync(token), ct);

    public async Task<PayrollNoveltyResponse> CreateNoveltyAsync(CreatePayrollNoveltyRequest request, CancellationToken ct)
    {
        return await db.InTenantTransactionAsync(async token =>
        {
            var employee = await db.PayrollEmployees.SingleOrDefaultAsync(x => x.Id == request.EmployeeId, token)
                ?? throw new NotFoundException("Empleado", request.EmployeeId);
            var concept = await db.PayrollConcepts.SingleOrDefaultAsync(x => x.Id == request.ConceptId && x.IsActive, token)
                ?? throw new NotFoundException("Concepto", request.ConceptId);
            if (await db.PayrollRuns.AnyAsync(x => x.Year == request.Year && x.Month == request.Month && x.Status != PayrollRunStatus.Draft, token))
                throw new DomainException("payroll_period_immutable", "El período ya tiene un rol contabilizado; use una corrección trazable.");
            if (concept.Kind is not (PayrollConceptKind.Income or PayrollConceptKind.Deduction or PayrollConceptKind.Provision))
                throw new DomainException("payroll_concept_kind_invalid", "El concepto no es válido para novedades.");
            var novelty = PayrollNovelty.Create(tenant.RequireTenantId(), employee.Id, concept.Id, request.Year,
                request.Month, request.Quantity, request.Amount, request.SupportReference, tenant.UserId, clock.GetUtcNow());
            db.PayrollNovelties.Add(novelty);
            await db.SaveChangesAsync(token);
            return new PayrollNoveltyResponse(novelty.Id, employee.Id, employee.FullName, concept.Id, concept.Code,
                concept.Name, novelty.Year, novelty.Month, novelty.Quantity, novelty.Amount, novelty.SupportReference!,
                novelty.RecordedBy, novelty.RecordedAtUtc, novelty.IsConsumed);
        }, ct);
    }

    public Task<IReadOnlyList<PayrollNoveltyResponse>> ListNoveltiesAsync(int year, int month, CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<PayrollNoveltyResponse>>(async token =>
            await (from n in db.PayrollNovelties.AsNoTracking()
                   join e in db.PayrollEmployees.AsNoTracking() on n.EmployeeId equals e.Id
                   join c in db.PayrollConcepts.AsNoTracking() on n.ConceptId equals c.Id
                   where n.Year == year && n.Month == month
                   orderby e.FullName, c.Code
                   select new PayrollNoveltyResponse(n.Id, e.Id, e.FullName, c.Id, c.Code, c.Name, n.Year, n.Month,
                       n.Quantity, n.Amount, n.SupportReference!, n.RecordedBy, n.RecordedAtUtc, n.IsConsumed)).ToListAsync(token), ct);

    public Task<PayrollRunResponse> GenerateAsync(int year, int month, DateOnly accountingDate, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var tenantId = tenant.RequireTenantId();
            var start = new DateOnly(year, month, 1);
            var end = start.AddMonths(1).AddDays(-1);
            if (accountingDate == default) throw new DomainException("payroll_accounting_date_invalid", "La fecha contable es obligatoria.");
            var existing = await db.PayrollRuns.Where(x => x.Year == year && x.Month == month && x.Status == PayrollRunStatus.Draft && x.CorrectsRunId == null)
                .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(token);
            var posted = await db.PayrollRuns.AnyAsync(x => x.Year == year && x.Month == month && x.Status != PayrollRunStatus.Draft, token);
            if (posted) throw new DomainException("payroll_period_immutable", "El período ya está contabilizado; genere una corrección enlazada.");
            var employees = await db.PayrollEmployees.Where(x => x.Status == PayrollEmployeeStatus.Active && x.HireDate <= start && (x.TerminationDate == null || x.TerminationDate >= end)).OrderBy(x => x.FullName).ToListAsync(token);
            var partialEmployment = await db.PayrollEmployees.AnyAsync(x => x.Status == PayrollEmployeeStatus.Active && x.HireDate <= end && (x.TerminationDate == null || x.TerminationDate >= start) && (x.HireDate > start || x.TerminationDate < end), token);
            if (partialEmployment) throw new DomainException("payroll_proration_not_configured", "Hay empleados que ingresaron o salieron a mitad de mes; defina la regla de prorrateo antes de generar este período.");
            if (employees.Count == 0) throw new DomainException("payroll_employees_missing", "No hay empleados activos durante el mes completo.");

            var concepts = await db.PayrollConcepts.Where(x => x.IsActive).ToListAsync(token);
            var baseConcept = concepts.SingleOrDefault(x => x.Code == "BASE_SALARY" && x.Kind == PayrollConceptKind.Income)
                ?? throw new DomainException("payroll_base_salary_concept_missing", "Configure un concepto de ingreso con código BASE_SALARY y sus cuentas contables antes de generar la nómina.");
            var parameters = await db.PayrollParameterVersions.Where(x => x.EffectiveFrom <= end && (x.EffectiveTo == null || x.EffectiveTo >= start)).ToListAsync(token);
            var novelties = await db.PayrollNovelties.Where(x => x.Year == year && x.Month == month && !x.IsConsumed).ToListAsync(token);
            var run = existing ?? PayrollRun.Create(tenantId, year, month, 1, accountingDate, null, clock.GetUtcNow(), tenant.UserId);
            if (existing is null) db.PayrollRuns.Add(run);
            var oldLines = await db.PayrollLines.Where(x => x.PayrollRunId == run.Id).ToListAsync(token);
            db.PayrollLines.RemoveRange(oldLines);
            foreach (var novelty in novelties)
            {
                var employee = employees.SingleOrDefault(x => x.Id == novelty.EmployeeId);
                var concept = concepts.SingleOrDefault(x => x.Id == novelty.ConceptId);
                if (employee is null || concept is null) throw new DomainException("payroll_novelty_invalid", "Una novedad pertenece a un empleado inactivo o un concepto sin configurar.");
            }
            var lines = new List<PayrollLine>();
            foreach (var employee in employees)
            {
                lines.Add(MakeLine(tenantId, run, employee, baseConcept, null, null, "Sueldo mensual", employee.MonthlySalary, employee.MonthlySalary, 1m));
                // Los ingresos van primero: descuentos y provisiones porcentuales se calculan sobre el ingreso total del mes.
                var employeeNovelties = novelties.Where(x => x.EmployeeId == employee.Id)
                    .OrderBy(x => concepts.Single(c => c.Id == x.ConceptId).Kind).ThenBy(x => x.RecordedAtUtc);
                foreach (var novelty in employeeNovelties)
                {
                    var concept = concepts.Single(x => x.Id == novelty.ConceptId);
                    var parameter = parameters.Where(x => x.ConceptId == concept.Id && x.EffectiveFrom <= start && (x.EffectiveTo == null || x.EffectiveTo >= end)).OrderByDescending(x => x.Version).FirstOrDefault();
                    var basis = concept.Kind == PayrollConceptKind.Income
                        ? employee.MonthlySalary
                        : lines.Where(l => l.EmployeeId == employee.Id && l.Kind == PayrollConceptKind.Income).Sum(l => l.Amount);
                    var amount = novelty.Amount ?? Calculate(parameter ?? throw new DomainException("payroll_parameter_missing", $"Falta parámetro vigente todo el mes para el concepto {concept.Code}."), basis, novelty.Quantity);
                    lines.Add(MakeLine(tenantId, run, employee, concept, parameter, novelty, concept.Name, amount, basis, novelty.Quantity));
                }
            }
            db.PayrollLines.AddRange(lines);
            await db.SaveChangesAsync(token);
            return await GetRunCoreAsync(run.Id, token);
        }, ct);

    public Task<PayrollRunResponse> GetRunAsync(Guid id, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token => await GetRunCoreAsync(id, token), ct);

    public Task<IReadOnlyList<PayrollRunResponse>> ListRunsAsync(int? year, int? month, CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<PayrollRunResponse>>(async token =>
        {
            var ids = await db.PayrollRuns.AsNoTracking().Where(x => (!year.HasValue || x.Year == year) && (!month.HasValue || x.Month == month))
                .OrderByDescending(x => x.Year).ThenByDescending(x => x.Month).ThenBy(x => x.Revision).Select(x => x.Id).ToListAsync(token);
            var result = new List<PayrollRunResponse>(ids.Count);
            foreach (var id in ids) result.Add(await GetRunCoreAsync(id, token));
            return result;
        }, ct);

    public Task<PayrollRunResponse> PostAsync(Guid id, CancellationToken ct) =>
        db.InSharedTenantTransactionAsync(shared, async token =>
        {
            var run = await db.PayrollRuns.SingleOrDefaultAsync(x => x.Id == id, token) ?? throw new NotFoundException("Rol", id);
            if (run.Status is PayrollRunStatus.Posted or PayrollRunStatus.Corrected) return await GetRunCoreAsync(id, token);
            var lines = await db.PayrollLines.Where(x => x.PayrollRunId == id).ToListAsync(token);
            if (lines.Count == 0) throw new DomainException("payroll_run_empty", "No se puede contabilizar un rol vacío.");
            if (run.CorrectsRunId is Guid originalId)
            {
                var original = await db.PayrollRuns.SingleOrDefaultAsync(x => x.Id == originalId && x.Status == PayrollRunStatus.Posted, token)
                    ?? throw new DomainException("payroll_correction_original_invalid", "El rol original no existe o ya fue corregido.");
                var reversal = await accounting.ReverseAsync(original.JournalEntryId!.Value, run.AccountingDate,
                    $"Corrección de rol {original.Year}-{original.Month:00}, revisión {original.Revision}", $"payroll:correction:reverse:{run.Id}", token);
                original.MarkCorrected(reversal.JournalEntryId);
                var posting = await accounting.PostAsync(BuildPosting(run, lines, $"Corrección de nómina {run.Year}-{run.Month:00} rev. {run.Revision}"), token);
                run.MarkPosted(posting.JournalEntryId, clock.GetUtcNow(), tenant.UserId);
            }
            else
            {
                var posting = await accounting.PostAsync(BuildPosting(run, lines, $"Nómina {run.Year}-{run.Month:00} rev. {run.Revision}"), token);
                run.MarkPosted(posting.JournalEntryId, clock.GetUtcNow(), tenant.UserId);
            }
            foreach (var noveltyId in lines.Where(x => x.NoveltyId.HasValue).Select(x => x.NoveltyId!.Value).Distinct())
            {
                var novelty = await db.PayrollNovelties.SingleAsync(x => x.Id == noveltyId, token);
                novelty.MarkConsumed();
            }
            await db.SaveChangesAsync(token);
            return await GetRunCoreAsync(id, token);
        }, ct);

    public Task<PayrollRunResponse> CreateCorrectionAsync(Guid id, CreatePayrollCorrectionRequest request, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var original = await db.PayrollRuns.SingleOrDefaultAsync(x => x.Id == id && x.Status == PayrollRunStatus.Posted, token)
                ?? throw new NotFoundException("Rol contabilizado", id);
            if (await db.PayrollRuns.AnyAsync(x => x.CorrectsRunId == id, token)) throw new DomainException("payroll_correction_exists", "El rol ya tiene una corrección registrada.");
            var correction = PayrollRun.Create(tenant.RequireTenantId(), original.Year, original.Month, original.Revision + 1,
                request.AccountingDate, original.Id, clock.GetUtcNow(), tenant.UserId);
            db.PayrollRuns.Add(correction);
            var lines = await db.PayrollLines.Where(x => x.PayrollRunId == id).ToListAsync(token);
            var adjustments = request.AdjustedAmounts.ToDictionary(x => x.PayrollLineId, x => x.Amount);
            if (adjustments.Keys.Any(key => lines.All(line => line.Id != key)))
                throw new NotFoundException("Línea del rol", adjustments.Keys.First(key => lines.All(line => line.Id != key)));
            var updatedLines = lines.Select(line => PayrollLine.Create(tenant.RequireTenantId(), correction.Id, line.EmployeeId,
                line.ConceptId, line.ParameterVersionId, line.NoveltyId, line.ConceptCode, $"Corrección: {line.Description}", line.Kind,
                line.EmployeeName, line.EmployeeIdentification, line.BasisAmount, line.Quantity,
                adjustments.GetValueOrDefault(line.Id, line.Amount), line.DebitAccountCode, line.CreditAccountCode));
            db.PayrollLines.AddRange(updatedLines);
            await db.SaveChangesAsync(token);
            return await GetRunCoreAsync(correction.Id, token);
        }, ct);

    public Task<IReadOnlyList<PayrollObligationResponse>> ListObligationsAsync(int? year, int? month, CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<PayrollObligationResponse>>(async token =>
        {
            var lines = await (from r in db.PayrollRuns.AsNoTracking()
                               join l in db.PayrollLines.AsNoTracking() on r.Id equals l.PayrollRunId
                               where r.Status == PayrollRunStatus.Posted && (!year.HasValue || r.Year == year)
                                   && (!month.HasValue || r.Month == month)
                               select new { Run = r, Line = l }).ToListAsync(token);
            return lines.GroupBy(x => new
            {
                x.Run.Id,
                x.Run.Year,
                x.Run.Month,
                x.Run.Revision,
                x.Line.EmployeeId,
                x.Line.EmployeeName,
                x.Line.EmployeeIdentification,
                x.Run.JournalEntryId
            })
                .Select(g => new PayrollObligationResponse(g.Key.Id, g.Key.Year, g.Key.Month, g.Key.Revision,
                    g.Key.EmployeeId, g.Key.EmployeeName, g.Key.EmployeeIdentification,
                    g.Where(x => x.Line.Kind == PayrollConceptKind.Income).Sum(x => x.Line.Amount)
                    - g.Where(x => x.Line.Kind == PayrollConceptKind.Deduction).Sum(x => x.Line.Amount),
                    g.Key.JournalEntryId))
                .Where(x => x.AmountDue > 0m).OrderByDescending(x => x.Year).ThenByDescending(x => x.Month)
                .ThenBy(x => x.EmployeeName).ToList();
        }, ct);

    public Task<IReadOnlyList<PayrollLineResponse>> EmployeeMovementsAsync(Guid employeeId, int? year, int? month, CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<PayrollLineResponse>>(async token =>
        {
            var lines = await (from l in db.PayrollLines.AsNoTracking()
                               join r in db.PayrollRuns.AsNoTracking() on l.PayrollRunId equals r.Id
                               where l.EmployeeId == employeeId && (!year.HasValue || r.Year == year)
                                   && (!month.HasValue || r.Month == month)
                               orderby r.Year descending, r.Month descending, l.ConceptCode
                               select l).ToListAsync(token);
            return lines.Select(ToLineResponse).ToList();
        }, ct);

    private async Task<PayrollRunResponse> GetRunCoreAsync(Guid id, CancellationToken ct)
    {
        var run = await db.PayrollRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Rol", id);
        var lines = await db.PayrollLines.AsNoTracking().Where(x => x.PayrollRunId == id).OrderBy(x => x.EmployeeName).ThenBy(x => x.Kind).ThenBy(x => x.ConceptCode).ToListAsync(ct);
        var slips = lines.GroupBy(x => new { x.EmployeeId, x.EmployeeName, x.EmployeeIdentification }).Select(g =>
        {
            var rows = g.Select(ToLineResponse).ToList();
            var income = g.Where(x => x.Kind == PayrollConceptKind.Income).Sum(x => x.Amount);
            var deduction = g.Where(x => x.Kind == PayrollConceptKind.Deduction).Sum(x => x.Amount);
            var provision = g.Where(x => x.Kind == PayrollConceptKind.Provision).Sum(x => x.Amount);
            return new PayrollEmployeeSlipResponse(g.Key.EmployeeId, g.Key.EmployeeName, g.Key.EmployeeIdentification,
                income, deduction, provision, income - deduction, rows);
        }).ToList();
        var totalIncome = slips.Sum(x => x.IncomeTotal); var totalDeduction = slips.Sum(x => x.DeductionTotal);
        var totalProvision = slips.Sum(x => x.ProvisionTotal);
        return new PayrollRunResponse(run.Id, run.Year, run.Month, run.Revision, run.Status, run.AccountingDate,
            run.CorrectsRunId, run.JournalEntryId, run.ReversalJournalEntryId, run.CreatedAtUtc, run.CreatedBy,
            run.PostedAtUtc, totalIncome, totalDeduction, totalProvision, totalIncome - totalDeduction, slips);
    }

    private static PayrollLine MakeLine(Guid tenantId, PayrollRun run, PayrollEmployee employee, PayrollConcept concept,
        PayrollParameterVersion? parameter, PayrollNovelty? novelty, string description, decimal amount, decimal basis, decimal quantity) =>
        PayrollLine.Create(tenantId, run.Id, employee.Id, concept.Id, parameter?.Id, novelty?.Id, concept.Code,
            description, concept.Kind, employee.FullName, employee.Identification, basis, quantity,
            decimal.Round(amount, 2, MidpointRounding.AwayFromZero), concept.DebitAccountCode, concept.CreditAccountCode);

    private static decimal Calculate(PayrollParameterVersion version, decimal basis, decimal quantity)
    {
        var amount = version.Mode switch
        {
            PayrollCalculationMode.SalaryPercentage or PayrollCalculationMode.GrossIncomePercentage => basis * version.Value,
            PayrollCalculationMode.FixedMonthly => version.Value,
            PayrollCalculationMode.QuantityRate => quantity * version.Value,
            PayrollCalculationMode.ManualAmount => throw new DomainException("payroll_manual_amount_required", "El concepto requiere importe manual en la novedad."),
            _ => throw new DomainException("payroll_calculation_mode_invalid", "Método de cálculo desconocido.")
        };
        if (version.CapAmount.HasValue) amount = Math.Min(amount, version.CapAmount.Value);
        return decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
    }

    private static PostingRequest BuildPosting(PayrollRun run, IReadOnlyList<PayrollLine> lines, string description)
    {
        var entries = new Dictionary<string, (decimal Debit, decimal Credit)>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            var debit = entries.GetValueOrDefault(line.DebitAccountCode);
            entries[line.DebitAccountCode] = (debit.Debit + line.Amount, debit.Credit);
            var credit = entries.GetValueOrDefault(line.CreditAccountCode);
            entries[line.CreditAccountCode] = (credit.Debit, credit.Credit + line.Amount);
        }
        var postingLines = entries.Select(x =>
        {
            var net = x.Value.Debit - x.Value.Credit;
            return new PostingLine(x.Key, Math.Max(net, 0m), Math.Max(-net, 0m), $"Nómina {run.Year}-{run.Month:00} · {x.Key}");
        }).Where(x => x.Debit > 0m || x.Credit > 0m).ToList();
        if (postingLines.Count < 2) throw new DomainException("payroll_posting_unbalanced", "Las cuentas configuradas no producen un asiento balanceado.");
        return new PostingRequest($"payroll:run:{run.Id}", "payroll", "payroll-run", run.Id,
            run.AccountingDate, description, postingLines);
    }

    private static bool Overlaps(DateOnly aStart, DateOnly? aEnd, DateOnly bStart, DateOnly? bEnd) =>
        aStart <= (bEnd ?? DateOnly.MaxValue) && bStart <= (aEnd ?? DateOnly.MaxValue);
    private static PayrollEmployeeResponse EmployeeResponse(PayrollEmployee x) => new(x.Id, x.Identification, x.FullName, x.Position, x.HireDate, x.TerminationDate, x.MonthlySalary, x.Status);
    private static PayrollConceptResponse ConceptResponse(PayrollConcept x) => new(x.Id, x.Code, x.Name, x.Kind, x.DebitAccountCode, x.CreditAccountCode, x.IsActive);
    private static PayrollLineResponse ToLineResponse(PayrollLine x) => new(x.Id, x.EmployeeId, x.EmployeeName, x.EmployeeIdentification, x.ConceptCode, x.Description, x.Kind, x.BasisAmount, x.Quantity, x.Amount, x.DebitAccountCode, x.CreditAccountCode);
}
