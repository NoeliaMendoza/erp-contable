using ERP.Frontend.Modules.Payroll;

namespace ERP.UnitTests.Frontend;

public sealed class PayrollDisplayTextTests
{
    [Theory]
    [InlineData("Draft", "Borrador")]
    [InlineData("Posted", "Contabilizado")]
    [InlineData("Corrected", "Corregido")]
    [InlineData("Otro", "Otro")]
    public void Estado_del_rol_se_muestra_en_espanol(string status, string expected)
    {
        var run = new PayrollRun(Guid.NewGuid(), 2026, 12, 1, status, new DateOnly(2026, 12, 31), null, null, null,
            DateTimeOffset.UtcNow, null, null, 0m, 0m, 0m, 0m, []);

        Assert.Equal(expected, run.StatusText);
        Assert.Equal("12/2026", run.PeriodText);
        Assert.Equal("Revisión 1", run.RevisionText);
    }

    [Theory]
    [InlineData("Income", "Ingreso")]
    [InlineData("Deduction", "Descuento")]
    [InlineData("Provision", "Provisión")]
    [InlineData("Otro", "Otro")]
    public void Tipo_de_linea_se_muestra_en_espanol(string kind, string expected)
    {
        var line = new PayrollLine(Guid.NewGuid(), Guid.NewGuid(), "Ana", "0102", "BASE_SALARY", "Sueldo mensual", kind,
            520m, 1m, 520m, "5.1.1", "2.1.1");

        Assert.Equal(expected, line.KindText);
    }
}
