using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Sales;

namespace ERP.Frontend.Modules.Reporting;

public sealed record ReportingExportData(
    DateOnly From,
    DateOnly To,
    IReadOnlyList<SalesReportItem> Sales,
    IReadOnlyList<StockItem> LowStock,
    IReadOnlyList<JournalEntryReportItem> Journal,
    IReadOnlyList<LedgerReportItem> Ledger,
    string? CompanyName = null);

public sealed record ReportingExportFile(string FileName, byte[] Content);

/// <summary>
/// Escribe un libro XLSX minimo con las consultas ya paginadas por el servidor.
/// Se usa Open XML directamente para no anadir una dependencia de licencia al modulo.
/// </summary>
public static class ExcelReportWriter
{
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace Xml = "http://www.w3.org/XML/1998/namespace";

    public static ReportingExportFile Create(ReportingExportData data) =>
        Package($"orvix-reportes-{data.From:yyyyMMdd}-{data.To:yyyyMMdd}.xlsx", "Reportes", WorksheetDocument(data));

    /// <summary>
    /// Libro de una sola hoja a partir de filas genéricas: los <see cref="decimal"/> se escriben como
    /// números y el resto como texto; una fila vacía deja una línea en blanco.
    /// </summary>
    public static ReportingExportFile CreateSheet(string fileName, string sheetName, IEnumerable<IReadOnlyList<object?>> rows) =>
        Package(fileName, sheetName, SheetDocument(rows
            .Select(row => (IReadOnlyList<ExportCell>)row
                .Select(value => value is decimal number ? Number(number) : new ExportCell(value?.ToString() ?? string.Empty))
                .ToArray())
            .ToList()));

    private static ReportingExportFile Package(string fileName, string sheetName, XDocument sheet)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "[Content_Types].xml", ContentTypesDocument());
            WriteEntry(archive, "_rels/.rels", PackageRelationshipsDocument());
            WriteEntry(archive, "xl/workbook.xml", WorkbookDocument(sheetName));
            WriteEntry(archive, "xl/_rels/workbook.xml.rels", WorkbookRelationshipsDocument());
            WriteEntry(archive, "xl/worksheets/sheet1.xml", sheet);
        }

        return new ReportingExportFile(fileName, stream.ToArray());
    }

    private static XDocument ContentTypesDocument() =>
        new(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(ContentTypes + "Types",
                new XElement(ContentTypes + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(ContentTypes + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                new XElement(ContentTypes + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
                new XElement(ContentTypes + "Override", new XAttribute("PartName", "/xl/worksheets/sheet1.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))));

    private static XDocument PackageRelationshipsDocument() =>
        new(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(PackageRelationships + "Relationships",
                new XElement(PackageRelationships + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                    new XAttribute("Target", "xl/workbook.xml"))));

    private static XDocument WorkbookDocument(string sheetName) =>
        new(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(Spreadsheet + "workbook",
                new XAttribute(XNamespace.Xmlns + "r", Relationships),
                new XElement(Spreadsheet + "sheets",
                    new XElement(Spreadsheet + "sheet",
                        new XAttribute("name", sheetName),
                        new XAttribute("sheetId", "1"),
                        new XAttribute(Relationships + "id", "rId1")))));

    private static XDocument WorkbookRelationshipsDocument() =>
        new(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(PackageRelationships + "Relationships",
                new XElement(PackageRelationships + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                    new XAttribute("Target", "worksheets/sheet1.xml"))));

    private static XDocument WorksheetDocument(ReportingExportData data)
    {
        var rows = new List<IReadOnlyList<ExportCell>>
        {
            Cells("Reporte Orvix", $"Periodo: {data.From:dd/MM/yyyy} - {data.To:dd/MM/yyyy}"),
        };

        // La empresa activa identifica el archivo cuando se comparte fuera de Orvix.
        if (!string.IsNullOrWhiteSpace(data.CompanyName))
        {
            rows.Add(Cells("Empresa", data.CompanyName));
        }

        rows.AddRange(
        [
            Array.Empty<ExportCell>(),
            // Cada sección lleva su título en una fila propia; los encabezados quedan alineados con los datos.
            Cells("Ventas por fecha"),
            Cells("Fecha", "Numero", "Cliente", "Estado", "Total USD"),
        ]);

        rows.AddRange(data.Sales.Select(s =>
            Cells(s.SaleDateLabel, s.Number, s.CustomerName, s.StatusLabel, Number(s.Total))));
        rows.Add(Array.Empty<ExportCell>());
        rows.Add(Cells("Existencias bajo minimo"));
        rows.Add(Cells("SKU", "Articulo", "Existencia", "Minimo", "Valor USD"));
        rows.AddRange(data.LowStock.Select(item =>
            Cells(item.Sku, item.Name, item.QuantityLabel, item.MinimumLabel, Number(item.TotalValue))));
        rows.Add(Array.Empty<ExportCell>());
        rows.Add(Cells("Libro diario"));
        rows.Add(Cells("Fecha", "Descripcion", "Origen", "Estado", "Debe USD", "Haber USD"));
        foreach (var entry in data.Journal)
        {
            rows.Add(Cells(entry.DateLabel, entry.Description, entry.SourceLabel, entry.StatusLabel,
                Number(entry.TotalDebit), Number(entry.TotalCredit)));
        }

        rows.Add(Array.Empty<ExportCell>());
        rows.Add(Cells("Libro mayor"));
        rows.Add(Cells("Codigo", "Cuenta", "Debe USD", "Haber USD", "Saldo USD"));
        rows.AddRange(data.Ledger.Select(item =>
            Cells(item.AccountCode, item.AccountName, Number(item.Debit), Number(item.Credit),
                Number(decimal.Abs(item.Debit - item.Credit)))));

        return SheetDocument(rows);
    }

    private static XDocument SheetDocument(IReadOnlyList<IReadOnlyList<ExportCell>> rows)
    {
        var sheetData = new XElement(Spreadsheet + "sheetData");
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = new XElement(Spreadsheet + "row", new XAttribute("r", rowIndex + 1));
            for (var columnIndex = 0; columnIndex < rows[rowIndex].Count; columnIndex++)
            {
                row.Add(Cell(rows[rowIndex][columnIndex], columnIndex, rowIndex));
            }

            sheetData.Add(row);
        }

        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(Spreadsheet + "worksheet",
                new XAttribute(XNamespace.Xmlns + "r", Relationships),
                sheetData));
    }

    private static XElement Cell(ExportCell cell, int columnIndex, int rowIndex)
    {
        var element = new XElement(Spreadsheet + "c",
            new XAttribute("r", $"{ColumnName(columnIndex)}{rowIndex + 1}"));
        if (cell.IsNumber)
        {
            element.Add(new XElement(Spreadsheet + "v", cell.Value));
        }
        else
        {
            element.Add(new XAttribute("t", "inlineStr"),
                new XElement(Spreadsheet + "is",
                    new XElement(Spreadsheet + "t", new XAttribute(Xml + "space", "preserve"), cell.Value)));
        }

        return element;
    }

    private static ExportCell[] Cells(params ExportCell[] cells) => cells;

    private static ExportCell Number(decimal value) => new(value.ToString("0.00", CultureInfo.InvariantCulture), true);

    private static string ColumnName(int index)
    {
        var name = new StringBuilder();
        for (var value = index + 1; value > 0; value = (value - 1) / 26)
        {
            name.Insert(0, (char)('A' + (value - 1) % 26));
        }

        return name.ToString();
    }

    private static void WriteEntry(ZipArchive archive, string path, XDocument document)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(document.ToString(SaveOptions.DisableFormatting));
    }

    private sealed record ExportCell(string Value, bool IsNumber = false)
    {
        public static implicit operator ExportCell(string value) => new(value);
    }
}
