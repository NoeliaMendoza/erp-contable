using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Reporting;

namespace ERP.UnitTests.Frontend;

public sealed class AccountCodeComparerTests
{
    [Fact]
    public void Ordena_los_codigos_del_plan_por_numero_y_no_por_texto()
    {
        string[] codes = ["1.1.10", "2", "1.1.2", "1.10", "1.1", "DEMO-1101", "1.2", "1", "1.1.1", "1.1.3.4", "1.1.3"];

        var sorted = codes.OrderBy(c => c, AccountCodeComparer.Instance).ToArray();

        Assert.Equal(["1", "1.1", "1.1.1", "1.1.2", "1.1.3", "1.1.3.4", "1.1.10", "1.2", "1.10", "2", "DEMO-1101"], sorted);
    }

    [Theory]
    [InlineData("1.01", "1.1")]
    [InlineData(null, "1")]
    [InlineData("A-9", "A-10")]
    public void Compara_ceros_nulos_y_letras_de_forma_estable(string? first, string second)
    {
        Assert.True(AccountCodeComparer.Instance.Compare(first, second) < 0);
        Assert.True(AccountCodeComparer.Instance.Compare(second, first) > 0);
        Assert.Equal(0, AccountCodeComparer.Instance.Compare(second, second));
    }

    [Fact]
    public void El_mayor_del_reporte_respeta_el_orden_numerico()
    {
        static JournalLineReportItem Line(string code) => new(1, Guid.NewGuid(), code, "Cuenta " + code, 1m, 0m, null);
        var entry = new JournalEntryReportItem(Guid.NewGuid(), new DateOnly(2026, 12, 1), "Prueba", "Posted", "manual", "entry",
            Guid.NewGuid(), DateTimeOffset.UtcNow, 3m, 3m, [Line("1.1.10"), Line("1.1.2"), Line("1.1.1")]);

        var codes = LedgerReportCalculator.FromEntries([entry]).Select(i => i.AccountCode).ToArray();

        Assert.Equal(["1.1.1", "1.1.2", "1.1.10"], codes);
    }
}
