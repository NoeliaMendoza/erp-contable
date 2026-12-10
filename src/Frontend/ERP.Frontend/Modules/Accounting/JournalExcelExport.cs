using ERP.Frontend.Modules.Reporting;

namespace ERP.Frontend.Modules.Accounting;

/// <summary>
/// Hoja de Excel del libro diario en formato de partidas: encabezado «Partida N» con la fecha,
/// cuentas cargadas, cuentas abonadas con sangría, glosa con las sumas de la partida y
/// «Sumas iguales» al final.
/// </summary>
public static class JournalExcelExport
{
    private const string CreditIndent = "      ";

    public static ReportingExportFile Create(IReadOnlyList<JournalEntryItem> entries, DateOnly? from, DateOnly? to)
    {
        var range = (from, to) switch
        {
            ({ } f, { } t) => $"Del {f:dd/MM/yyyy} al {t:dd/MM/yyyy}",
            ({ } f, null) => $"Desde el {f:dd/MM/yyyy}",
            (null, { } t) => $"Hasta el {t:dd/MM/yyyy}",
            _ => "Todas las partidas",
        };

        var rows = new List<IReadOnlyList<object?>>
        {
            new object?[] { "LIBRO DIARIO" },
            new object?[] { range },
            Array.Empty<object?>(),
            new object?[] { "Fecha", "Código", "Cuenta y detalle", "Debe USD", "Haber USD" },
        };

        // El servidor entrega del más reciente al más antiguo; el libro va en orden cronológico.
        var number = 0;
        foreach (var entry in entries.OrderBy(e => e.AccountingDate).ThenBy(e => e.PostedAtUtc))
        {
            number++;
            var title = $"Partida {number}{(entry.IsReversed ? " (reversada)" : string.Empty)}";
            rows.Add(new object?[] { entry.DateLabel, null, title });
            foreach (var line in entry.BookLines)
            {
                var name = line.IsCredit ? CreditIndent + line.AccountName : line.AccountName;
                rows.Add(new object?[]
                {
                    null, line.AccountCode, name,
                    line.Debit == 0m ? null : line.Debit,
                    line.Credit == 0m ? null : line.Credit,
                });
            }

            rows.Add(new object?[] { null, null, $"{entry.Description} ({entry.OriginLabel})", entry.TotalDebit, entry.TotalCredit });
            rows.Add(Array.Empty<object?>());
        }

        rows.Add(new object?[]
        {
            null, null, $"Sumas iguales, {entries.Count} partidas",
            entries.Sum(e => e.TotalDebit), entries.Sum(e => e.TotalCredit),
        });

        var suffix = (from, to) switch
        {
            ({ } f, { } t) => $"-{f:yyyyMMdd}-{t:yyyyMMdd}",
            _ => $"-{DateTime.Now:yyyyMMdd}",
        };
        return ExcelReportWriter.CreateSheet($"libro-diario{suffix}.xlsx", "Libro diario", rows);
    }
}
