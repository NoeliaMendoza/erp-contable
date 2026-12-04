using System.Net;
using System.Net.Http.Json;
using ERP.Modules.Purchases.Dtos;

namespace ERP.IntegrationTests.Api;

public sealed partial class PurchasesApiTests
{
    private static async Task AssertBankStatementImportAsync(HttpClient andina, HttpClient pacifico, Guid bankId)
    {
        var route = $"/api/v1/purchase-bank-accounts/{bankId:D}/statements";
        var valid = new BankStatementCsvRequest("""
            date,reference,amount,description
            2032-03-06,TR-001,-60.00,Transferencia
            2032-03-06,tr-001,-60,Duplicado
            """);
        var invalid = valid with { Csv = valid.Csv + "\n2032-03-06,TR-002,0,Monto inválido" };

        using var previewResponse = await andina.PostAsJsonAsync($"{route}/preview", invalid, Ct);
        previewResponse.EnsureSuccessStatusCode();
        var preview = (await previewResponse.Content.ReadFromJsonAsync<BankStatementPreview>(Ct))!;
        Assert.Equal(3, preview.TotalRows);
        Assert.Equal(-60m, Assert.Single(preview.AcceptedRows).Amount);
        Assert.Collection(preview.Issues,
            duplicate => Assert.Equal("bank_statement_duplicate_in_file", duplicate.Code),
            invalidRow => Assert.Equal("bank_statement_row_invalid", invalidRow.Code));
        using var foreignPreview = await pacifico.PostAsJsonAsync($"{route}/preview", valid, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignPreview.StatusCode);
        using var foreignImport = await pacifico.PostAsJsonAsync($"{route}/import", valid, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignImport.StatusCode);
        using var rejected = await andina.PostAsJsonAsync($"{route}/import", invalid, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);

        var imports = await Task.WhenAll(ImportAsync(andina, $"{route}/import", valid), ImportAsync(andina, $"{route}/import", valid));
        Assert.Contains(new BankStatementImportResponse(1, 1), imports);
        Assert.Contains(new BankStatementImportResponse(0, 2), imports);
        using var repeatedPreview = await andina.PostAsJsonAsync($"{route}/preview", valid, Ct);
        repeatedPreview.EnsureSuccessStatusCode();
        var repeated = (await repeatedPreview.Content.ReadFromJsonAsync<BankStatementPreview>(Ct))!;
        Assert.Empty(repeated.AcceptedRows);
        Assert.Collection(repeated.Issues,
            duplicate => Assert.Equal("bank_statement_duplicate_imported", duplicate.Code),
            duplicate => Assert.Equal("bank_statement_duplicate_in_file", duplicate.Code));
    }

    private static async Task<BankStatementImportResponse> ImportAsync(HttpClient client, string path, BankStatementCsvRequest csv)
    {
        using var response = await client.PostAsJsonAsync(path, csv, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<BankStatementImportResponse>(Ct))!;
    }
}
