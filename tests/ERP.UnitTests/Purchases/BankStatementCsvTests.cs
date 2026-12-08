using ERP.BuildingBlocks.Domain;
using ERP.Modules.Purchases.Services;

namespace ERP.UnitTests.Purchases;

public sealed class BankStatementCsvTests
{
    private const string Header = "date,reference,amount,description";

    [Fact]
    public void Previsualiza_cargos_y_abonos_y_detecta_referencias_repetidas_sin_distinguir_mayusculas()
    {
        var result = BankStatementCsv.Parse("\uFEFF" + """
            date,reference,amount,description
            2026-12-01,TR-001,-40.00,"Transferencia, proveedor"
            2026-12-01,tr-001,-40,Otra descripción
            2026-12-01,TR-001,40.00,Reintegro
            2026-12-02,TR-001,-40,Movimiento de otro día
            """);

        Assert.Equal(4, result.TotalRows);
        Assert.Equal([-40m, 40m, -40m], result.AcceptedRows.Select(row => row.Amount));
        Assert.Equal("Transferencia, proveedor", result.AcceptedRows[0].Description);
        var duplicate = Assert.Single(result.Issues);
        Assert.Equal(3, duplicate.RowNumber);
        Assert.Equal("bank_statement_duplicate_in_file", duplicate.Code);
    }

    [Theory]
    [InlineData("2026-02-30,TR-001,-40,Pago")]
    [InlineData("2026-12-01,,-40,Pago")]
    [InlineData("2026-12-01,TR-001,0,Pago")]
    [InlineData("2026-12-01,TR-001,-40.011,Pago")]
    [InlineData("2026-12-01,TR-001,10000000000000000,Pago")]
    [InlineData("2026-12-01,TR-001,-40")]
    [InlineData("2026-12-01,TR-001,-40,\"Descripción cerrada\"mal")]
    public void Reporta_la_fila_invalida_y_conserva_las_filas_validas(string invalidRow)
    {
        var result = BankStatementCsv.Parse($"{Header}\n{invalidRow}\n2026-12-02,TR-002,-60,Pago");

        Assert.Equal(2, result.TotalRows);
        Assert.Equal("TR-002", Assert.Single(result.AcceptedRows).Reference);
        var issue = Assert.Single(result.Issues);
        Assert.Equal(2, issue.RowNumber);
        Assert.Equal("bank_statement_row_invalid", issue.Code);
    }

    [Theory]
    [InlineData("", "bank_statement_file_invalid")]
    [InlineData("reference,date,amount,description", "bank_statement_header_invalid")]
    [InlineData(Header, "bank_statement_file_empty")]
    public void Rechaza_archivos_que_no_se_pueden_previsualizar(string csv, string code)
    {
        var error = Assert.Throws<DomainException>(() => BankStatementCsv.Parse(csv));
        Assert.Equal(code, error.Code);
    }

    [Fact]
    public void Limita_la_cantidad_de_movimientos()
    {
        var rows = Enumerable.Repeat("2026-12-01,TR-001,-40,Pago", BankStatementCsv.MaxRows + 1);
        var error = Assert.Throws<DomainException>(() => BankStatementCsv.Parse($"{Header}\n{string.Join('\n', rows)}"));

        Assert.Equal("bank_statement_too_many_rows", error.Code);
    }
}
