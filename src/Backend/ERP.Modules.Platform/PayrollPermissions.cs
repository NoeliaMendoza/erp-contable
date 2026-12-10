using ERP.BuildingBlocks.Security;

namespace ERP.Modules.Platform;

public static class PayrollPermissions
{
    public const string EmployeesRead = "payroll.employees.read";
    public const string EmployeesWrite = "payroll.employees.write";
    public const string ConceptsRead = "payroll.concepts.read";
    public const string ConceptsWrite = "payroll.concepts.write";
    public const string NoveltiesRead = "payroll.novelties.read";
    public const string NoveltiesWrite = "payroll.novelties.write";
    public const string RunsRead = "payroll.runs.read";
    public const string RunsGenerate = "payroll.runs.generate";
    public const string RunsPost = "payroll.runs.post";
    public const string RunsCorrect = "payroll.runs.correct";
    public const string ObligationsRead = "payroll.obligations.read";
}

public sealed class PayrollPermissionProvider : IPermissionProvider
{
    public IEnumerable<PermissionDefinition> GetPermissions() =>
    [
        new(PayrollPermissions.EmployeesRead, "payroll", "Consultar empleados y datos personales de nómina"),
        new(PayrollPermissions.EmployeesWrite, "payroll", "Registrar y modificar empleados de la empresa"),
        new(PayrollPermissions.ConceptsRead, "payroll", "Consultar conceptos, parámetros y cuentas de nómina"),
        new(PayrollPermissions.ConceptsWrite, "payroll", "Configurar conceptos, reglas versionadas y cuentas de nómina"),
        new(PayrollPermissions.NoveltiesRead, "payroll", "Consultar novedades registradas de nómina"),
        new(PayrollPermissions.NoveltiesWrite, "payroll", "Registrar novedades de nómina"),
        new(PayrollPermissions.RunsRead, "payroll", "Consultar roles preliminares y contabilizados"),
        new(PayrollPermissions.RunsGenerate, "payroll", "Calcular y revisar roles preliminares"),
        new(PayrollPermissions.RunsPost, "payroll", "Contabilizar roles de nómina aprobados"),
        new(PayrollPermissions.RunsCorrect, "payroll", "Corregir roles contabilizados con trazabilidad"),
        new(PayrollPermissions.ObligationsRead, "payroll", "Consultar obligaciones pendientes de pago"),
    ];
}
