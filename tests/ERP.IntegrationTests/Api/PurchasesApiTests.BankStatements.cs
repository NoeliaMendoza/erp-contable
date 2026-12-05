using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ERP.BuildingBlocks.Paging;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Purchases.Dtos;

namespace ERP.IntegrationTests.Api;

public sealed partial class PurchasesApiTests
{
    private static async Task AssertBankStatementImportAsync(HttpClient andina, HttpClient pacifico, Guid bankId)
    {
        var route = $"/api/v1/purchase-bank-accounts/{bankId:D}/statements";
        var summaryUrl = $"/api/v1/purchase-bank-accounts/{bankId:D}/reconciliation/summary?from=2032-03-01&to=2032-03-31";
        var before = (await andina.GetFromJsonAsync<BankReconciliationSummaryResponse>(summaryUrl, Ct))!;
        const string ledgerUrl = "/api/v1/accounting/trial-balance?from=2032-03-01&to=2032-03-31";
        var entriesBefore = (await andina.GetFromJsonAsync<TrialBalanceResponse>(ledgerUrl, Ct))!.Reconciliation;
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
        var after = (await andina.GetFromJsonAsync<BankReconciliationSummaryResponse>(summaryUrl, Ct))!;
        Assert.Equal(before.LedgerClosingBalance, after.LedgerClosingBalance);
        Assert.Equal(before.LedgerNetMovement, after.LedgerNetMovement);
        Assert.Equal(-60m, after.StatementNetMovement);
        Assert.Equal(entriesBefore, (await andina.GetFromJsonAsync<TrialBalanceResponse>(ledgerUrl, Ct))!.Reconciliation);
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

    private static async Task AssertBankReconciliationAsync(HttpClient andina, HttpClient pacifico, Guid bankId,
        Guid cashPaymentId, Guid transferId, Guid marchPeriodId)
    {
        var bankUrl = $"/api/v1/purchase-bank-accounts/{bankId:D}";
        var otherRows = new BankStatementCsvRequest("""
            date,reference,amount,description
            2032-03-07,TR-OTHER,-60.00,Otro movimiento
            2032-03-07,TR-AMOUNT,-59.00,Importe distinto
            2032-04-01,TR-001,-60.00,Fuera del intervalo
            2032-03-06,TR-001,60.00,Ingreso
            """);
        Assert.Equal(4, (await ImportAsync(andina, $"{bankUrl}/statements/import", otherRows)).ImportedCount);
        var route = $"{bankUrl}/reconciliation";
        var movements = (await andina.GetFromJsonAsync<PagedResult<BankMovementResponse>>($"{route}/movements", Ct))!;
        var movement = Assert.Single(movements.Items, row => row.Reference == "TR-001" && row.Amount < 0 && row.Date.Month == 3);
        var other = Assert.Single(movements.Items, row => row.Reference == "TR-OTHER");
        var differentAmount = Assert.Single(movements.Items, row => row.Reference == "TR-AMOUNT");
        var payments = (await andina.GetFromJsonAsync<PagedResult<PendingBankPaymentResponse>>($"{route}/payments", Ct))!;
        Assert.Equal(transferId, Assert.Single(payments.Items).Id);
        string Suggestions(Guid id) => $"{route}/payments?movementId={id:D}";
        var suggestions = (await andina.GetFromJsonAsync<PagedResult<PendingBankPaymentResponse>>(Suggestions(movement.Id), Ct))!;
        Assert.Equal(transferId, Assert.Single(suggestions.Items).Id);
        foreach (var excluded in movements.Items.Where(row => row.Id != movement.Id && row.Id != other.Id))
            Assert.Empty((await andina.GetFromJsonAsync<PagedResult<PendingBankPaymentResponse>>(Suggestions(excluded.Id), Ct))!.Items);
        using var foreignSuggestions = await pacifico.GetAsync(Suggestions(movement.Id), Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignSuggestions.StatusCode);

        var matchUrl = $"{route}/movements/{movement.Id:D}/match";
        var request = new ReconcileBankMovementRequest(transferId);
        using var foreign = await pacifico.PostAsJsonAsync(matchUrl, request, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var foreignList = await pacifico.GetAsync($"{route}/payments", Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignList.StatusCode);
        using var notTransfer = await andina.PostAsJsonAsync(matchUrl, new ReconcileBankMovementRequest(cashPaymentId), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, notTransfer.StatusCode);
        using var wrongAmount = await andina.PostAsJsonAsync($"{route}/movements/{differentAmount.Id:D}/match", request, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongAmount.StatusCode);

        await ClosePeriodAsync(andina, marchPeriodId);
        try
        {
            using var closed = await andina.PostAsJsonAsync(matchUrl, request, Ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, closed.StatusCode);
            Assert.Equal("period_closed", (await closed.Content.ReadFromJsonAsync<JsonObject>(Ct))?["code"]?.GetValue<string>());
            Assert.Equal(0, (await ImportAsync(andina, $"{bankUrl}/statements/import", otherRows)).ImportedCount);
            var mixed = new BankStatementCsvRequest("""
                date,reference,amount,description
                2032-04-03,TR-NEW-APR,-10,Pago
                2032-03-08,TR-NEW-MAR,-10,Pago
                """);
            using var rejected = await andina.PostAsJsonAsync($"{bankUrl}/statements/import", mixed, Ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
            Assert.Equal("period_closed", (await rejected.Content.ReadFromJsonAsync<JsonObject>(Ct))?["code"]?.GetValue<string>());
            using var preview = await andina.PostAsJsonAsync($"{bankUrl}/statements/preview", mixed, Ct);
            preview.EnsureSuccessStatusCode();
            Assert.Equal(2, (await preview.Content.ReadFromJsonAsync<BankStatementPreview>(Ct))!.AcceptedRows.Count);
        }
        finally
        {
            await ReopenPeriodAsync(andina, marchPeriodId, "Habilitar prueba de conciliación");
        }

        using var response = await andina.PostAsJsonAsync(matchUrl, request, Ct);
        response.EnsureSuccessStatusCode();
        var reconciled = (await response.Content.ReadFromJsonAsync<BankMovementResponse>(Ct))!;
        Assert.Equal(transferId, reconciled.PurchasePaymentId);
        Assert.NotNull(reconciled.ReconciledAtUtc);
        await ClosePeriodAsync(andina, marchPeriodId);
        try
        {
            using var retry = await andina.PostAsJsonAsync(matchUrl, request, Ct);
            retry.EnsureSuccessStatusCode();
            Assert.Equal(reconciled, await retry.Content.ReadFromJsonAsync<BankMovementResponse>(Ct));
        }
        finally
        {
            await ReopenPeriodAsync(andina, marchPeriodId, "Restaurar período después de la prueba");
        }
        using var duplicate = await andina.PostAsJsonAsync($"{route}/movements/{other.Id:D}/match", request, Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(4, (await andina.GetFromJsonAsync<PagedResult<BankMovementResponse>>($"{route}/movements", Ct))!.TotalCount);
        Assert.Empty((await andina.GetFromJsonAsync<PagedResult<PendingBankPaymentResponse>>(Suggestions(other.Id), Ct))!.Items);
        Assert.Empty((await andina.GetFromJsonAsync<PagedResult<PendingBankPaymentResponse>>($"{route}/payments", Ct))!.Items);
        Assert.Equal(reconciled, Assert.Single((await andina.GetFromJsonAsync<PagedResult<BankMovementResponse>>(
            $"{route}/movements?reconciled=true", Ct))!.Items));

        var summaryUrl = $"{route}/summary?from=2032-03-01&to=2032-03-31";
        var summary = (await andina.GetFromJsonAsync<BankReconciliationSummaryResponse>(summaryUrl, Ct))!;
        Assert.Equal(-60m, summary.LedgerClosingBalance);
        Assert.Equal(-60m, summary.LedgerNetMovement);
        Assert.Equal(-119m, summary.StatementNetMovement);
        Assert.Equal(-59m, summary.Difference);
        Assert.Equal(1, summary.ReconciledCount);
        Assert.Equal(3, summary.PendingCount);
        var filtered = (await andina.GetFromJsonAsync<PagedResult<BankMovementResponse>>(
            $"{route}/movements?from=2032-03-06&to=2032-03-07", Ct))!;
        Assert.Equal(3, filtered.TotalCount);
        Assert.All(filtered.Items, item => Assert.InRange(item.Date, new DateOnly(2032, 3, 6), new DateOnly(2032, 3, 7)));
        using var incompleteRange = await andina.GetAsync($"{route}/movements?from=2032-03-06", Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, incompleteRange.StatusCode);
        using var foreignSummary = await pacifico.GetAsync(summaryUrl, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignSummary.StatusCode);
        using var invalidRange = await andina.GetAsync($"{route}/summary?from=2032-04-01&to=2032-03-31", Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidRange.StatusCode);
        const string balancesUrl = "/api/v1/treasury/account-balances?asOf=2032-03-31";
        var balances = (await andina.GetFromJsonAsync<TreasuryAccountBalanceResponse[]>(balancesUrl, Ct))!;
        Assert.Equal(-60m, Assert.Single(balances, account => account.BankId == bankId).ClosingBalance);
        Assert.Contains(balances, account => account.BankId is null);
        var foreignBalances = (await pacifico.GetFromJsonAsync<TreasuryAccountBalanceResponse[]>(balancesUrl, Ct))!;
        Assert.DoesNotContain(foreignBalances, account => account.BankId == bankId);

        var candidatesUrl = $"{route}/movements/{other.Id:D}/journal-candidates";
        Assert.Empty((await andina.GetFromJsonAsync<PagedResult<LedgerMatchLine>>(candidatesUrl, Ct))!.Items);
        var offsetCode = $"OFFSET-{Guid.NewGuid():N}"[..24];
        await CreateAccountAsync(andina, offsetCode);
        var journalRequest = new CreateManualJournalEntryRequest(Guid.NewGuid(), other.Date, "Transferencia TR-OTHER",
            [new(offsetCode, 60m, 0m, null), new(summary.AccountCode, 0m, 60m, null)]);
        using var journalResponse = await andina.PostAsJsonAsync("/api/v1/accounting/manual-entries", journalRequest, Ct);
        Assert.Equal(HttpStatusCode.Created, journalResponse.StatusCode);
        var journal = (await journalResponse.Content.ReadFromJsonAsync<ManualJournalEntryResponse>(Ct))!.Entry;
        var candidates = (await andina.GetFromJsonAsync<PagedResult<LedgerMatchLine>>(candidatesUrl, Ct))!;
        var candidate = Assert.Single(candidates.Items);
        Assert.Equal(journal.Id, candidate.JournalEntryId);
        Assert.Equal(-60m, candidate.Amount);
        Assert.Equal(2, candidate.LineNumber);
        using var foreignCandidates = await pacifico.GetAsync(candidatesUrl, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignCandidates.StatusCode);

        var aprilMovement = Assert.Single(movements.Items, row => row.Date.Month == 4);
        var journalMatchUrl = $"{route}/movements/{aprilMovement.Id:D}/match-journal-line";
        var journalMatch = new ReconcileBankJournalLineRequest(journal.Id, candidate.LineNumber);
        using var foreignJournalMatch = await pacifico.PostAsJsonAsync(journalMatchUrl, journalMatch, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignJournalMatch.StatusCode);
        using var wrongLine = await andina.PostAsJsonAsync(journalMatchUrl, journalMatch with { LineNumber = 1 }, Ct);
        Assert.Equal(HttpStatusCode.NotFound, wrongLine.StatusCode);
        using var wrongJournalAmount = await andina.PostAsJsonAsync(
            $"{route}/movements/{differentAmount.Id:D}/match-journal-line", journalMatch, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongJournalAmount.StatusCode);
        using var journalMatchResponse = await andina.PostAsJsonAsync(journalMatchUrl, journalMatch, Ct);
        journalMatchResponse.EnsureSuccessStatusCode();
        var journalMatched = (await journalMatchResponse.Content.ReadFromJsonAsync<BankMovementResponse>(Ct))!;
        Assert.Equal(journal.Id, journalMatched.JournalEntryId);
        Assert.Equal(candidate.LineNumber, journalMatched.JournalLineNumber);
        using var journalRetry = await andina.PostAsJsonAsync(journalMatchUrl, journalMatch, Ct);
        journalRetry.EnsureSuccessStatusCode();
        Assert.Equal(journalMatched, await journalRetry.Content.ReadFromJsonAsync<BankMovementResponse>(Ct));
        using var duplicateJournal = await andina.PostAsJsonAsync(
            $"{route}/movements/{other.Id:D}/match-journal-line", journalMatch, Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicateJournal.StatusCode);
        var aprilReconciled = (await andina.GetFromJsonAsync<PagedResult<BankMovementResponse>>(
            $"{route}/movements?reconciled=true&from=2032-04-01&to=2032-04-30", Ct))!;
        Assert.Equal(journalMatched, Assert.Single(aprilReconciled.Items));

        var discardUrl = $"{route}/movements/{other.Id:D}/discard";
        var discard = new DiscardBankMovementRequest("Movimiento ajeno al pago");
        using var foreignDiscard = await pacifico.PostAsJsonAsync(discardUrl, discard, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignDiscard.StatusCode);
        using var emptyReason = await andina.PostAsJsonAsync(discardUrl, new DiscardBankMovementRequest(" "), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, emptyReason.StatusCode);
        using var discardReconciled = await andina.PostAsJsonAsync($"{route}/movements/{movement.Id:D}/discard", discard, Ct);
        Assert.Equal(HttpStatusCode.Conflict, discardReconciled.StatusCode);
        using var discardResponse = await andina.PostAsJsonAsync(discardUrl, discard, Ct);
        discardResponse.EnsureSuccessStatusCode();
        var discarded = (await discardResponse.Content.ReadFromJsonAsync<BankMovementResponse>(Ct))!;
        Assert.Equal(discard.Reason, discarded.DiscardReason);
        Assert.NotNull(discarded.DiscardedAtUtc);
        using var discardRetry = await andina.PostAsJsonAsync(discardUrl, discard, Ct);
        discardRetry.EnsureSuccessStatusCode();
        Assert.Equal(discarded, await discardRetry.Content.ReadFromJsonAsync<BankMovementResponse>(Ct));
        using var matchDiscarded = await andina.PostAsJsonAsync($"{route}/movements/{other.Id:D}/match", request, Ct);
        Assert.Equal(HttpStatusCode.Conflict, matchDiscarded.StatusCode);
        var discardedPage = (await andina.GetFromJsonAsync<PagedResult<BankMovementResponse>>($"{route}/movements?discarded=true", Ct))!;
        Assert.Equal(discarded, Assert.Single(discardedPage.Items));
        var updatedSummary = (await andina.GetFromJsonAsync<BankReconciliationSummaryResponse>(summaryUrl, Ct))!;
        Assert.Equal(summary.StatementNetMovement, updatedSummary.StatementNetMovement);
        Assert.Equal(2, updatedSummary.PendingCount);
        Assert.Equal(1, updatedSummary.DiscardedCount);
        Assert.Empty((await andina.GetFromJsonAsync<PagedResult<LedgerMatchLine>>(candidatesUrl, Ct))!.Items);
    }
}
