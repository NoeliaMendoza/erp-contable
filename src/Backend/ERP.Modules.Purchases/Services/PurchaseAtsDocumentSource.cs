using ERP.Infrastructure.Persistence;
using ERP.Modules.Purchases.Data;
using ERP.Modules.Purchases.Models;
using ERP.Tributario.Identification;
using ERP.Tributario.Sri;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Purchases.Services;

public sealed class PurchaseAtsDocumentSource(PurchasesDbContext db) : IAtsDocumentSource
{
    public Task<IReadOnlyList<AtsSourceDocument>> ListAsync(DateOnly from, DateOnly through, CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<AtsSourceDocument>>(async token =>
        {
            var purchases = await db.Purchases.AsNoTracking().Where(purchase => purchase.Status == PurchaseStatus.Confirmed
                && purchase.PurchaseDate >= from && purchase.PurchaseDate <= through)
                .Select(purchase => new
                {
                    purchase.Id,
                    purchase.Number,
                    purchase.PurchaseDate,
                    purchase.TotalCost,
                    purchase.FiscalDocument,
                    IdentificationType = db.Suppliers.Where(supplier => supplier.Id == purchase.SupplierId)
                        .Select(supplier => supplier.IdentificationType).FirstOrDefault(),
                })
                .ToListAsync(token);
            return purchases.Select(purchase =>
            {
                var fiscal = purchase.FiscalDocument;
                var code = AtsIdentificationCatalog.FindCode(EcuadorIdentificationSubject.Supplier,
                    fiscal?.SupplierIdentificationType ?? purchase.IdentificationType, fiscal?.IssueDate ?? purchase.PurchaseDate);
                var issues = AtsPurchaseDocumentCatalog.Validate(fiscal?.DocumentType, fiscal?.SupportCode, fiscal?.IssueDate ?? purchase.PurchaseDate).ToList();
                if (fiscal is null)
                    issues.Add(new AtsIssue("ats_purchase_tax_breakdown_missing", "error", "Falta el desglose de bases imponibles e impuestos."));
                else if (AtsPaymentMethods.ValidatePurchase(fiscal.PaymentMethodCodes ?? [], fiscal.IssueDate, fiscal.DocumentTotal) is { } paymentIssue)
                    issues.Add(paymentIssue);
                if (code is null)
                    issues.Add(new AtsIssue("ats_purchase_identification_type_missing", "error", "El proveedor no tiene un tipo de identificación aplicable al ATS."));
                AtsXmlDetail? detail = null;
                if (fiscal is not null && issues.Count == 0)
                {
                    (detail, var issue) = PurchaseAtsXmlDetail.Build(purchase.Id, purchase.PurchaseDate, code, fiscal);
                    if (issue is not null)
                        issues.Add(issue);
                }
                return new AtsSourceDocument("purchase", purchase.Id, purchase.Number, purchase.PurchaseDate, purchase.TotalCost,
                    fiscal?.Vat, issues, code, fiscal?.IncomeWithholding?.Lines.Sum(line => line.Amount),
                    fiscal?.VatWithholding?.Lines.Sum(line => line.Amount))
                {
                    PurchaseXmlDetail = detail,
                };
            }).ToArray();
        }, ct);
}
