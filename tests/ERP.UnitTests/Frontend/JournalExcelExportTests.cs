using System.IO.Compression;
using ERP.Frontend.Modules.Accounting;

namespace ERP.UnitTests.Frontend;

public sealed class JournalExcelExportTests
{
    [Fact]
    public void Exporta_partidas_numeradas_en_orden_cronologico_con_sumas_iguales()
    {
        JournalEntryItem Entry(DateOnly date, string description, decimal amount) => new(
            Guid.NewGuid(), date, description, "Posted", "sales", "sale", Guid.NewGuid(),
            new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), amount, amount,
            [
                new JournalLineItem(1, Guid.NewGuid(), "1.1.02", "Clientes", amount, 0m, "Cobro pendiente"),
                new JournalLineItem(2, Guid.NewGuid(), "4.1.01", "Ventas", 0m, amount, null),
            ]);

        var entries = new[]
        {
            Entry(new DateOnly(2026, 12, 6), "Venta posterior", 20m),
            Entry(new DateOnly(2026, 12, 1), "Venta anterior", 10m),
        };

        var file = JournalExcelExport.Create(entries, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));

        Assert.Equal("libro-diario-20261201-20261231.xlsx", file.FileName);
        using var archive = new ZipArchive(new MemoryStream(file.Content));
        using var reader = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var sheet = reader.ReadToEnd();
        Assert.Contains("(Ventas, venta)", sheet);
        Assert.True(sheet.IndexOf("Venta anterior", StringComparison.Ordinal) < sheet.IndexOf("Venta posterior", StringComparison.Ordinal));
        Assert.Contains("<v>30.00</v>", sheet);
        Assert.Contains("Partida 1", sheet);
        Assert.Contains("Sumas iguales, 2 partidas", sheet);
        // La cuenta abonada va con sangría, después de la cargada.
        Assert.True(sheet.IndexOf(">Clientes<", StringComparison.Ordinal) < sheet.IndexOf(">      Ventas<", StringComparison.Ordinal));
    }
}
