using ERP.Infrastructure.Persistence;
using ERP.Modules.Sales.Data;
using ERP.Modules.Sales.Models;
using ERP.Tributario.Identification;
using ERP.Tributario.Sri;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Sales.Services;

public sealed class SaleAtsDocumentSource(SalesDbContext db) : IAtsDocumentSource
{
    public Task<IReadOnlyList<AtsSourceDocument>> ListAsync(DateOnly from, DateOnly through, CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<AtsSourceDocument>>(async token =>
        {
            var sales = await db.Sales.AsNoTracking().Where(sale => sale.Status == SaleStatus.Confirmed
                && sale.SaleDate >= from && sale.SaleDate <= through)
                .Select(sale => new
                {
                    sale.Id,
                    sale.Number,
                    sale.SaleDate,
                    sale.Total,
                    sale.Subtotal,
                    sale.TaxTotal,
                    sale.ElectronicStatus,
                    sale.FiscalDocument,
                    IdentificationType = db.Customers.Where(customer => customer.Id == sale.CustomerId)
                        .Select(customer => customer.IdentificationType).FirstOrDefault(),
                })
                .ToListAsync(token);
            var returns = await db.SaleReturnLines.AsNoTracking()
                .Join(db.SaleReturns.AsNoTracking().Where(row => row.ReturnDate >= from && row.ReturnDate <= through),
                    line => line.SaleReturnId, row => row.Id, (line, row) => new { row.Id, row.ReturnDate, line.Subtotal, line.Tax })
                .GroupBy(row => new { row.Id, row.ReturnDate })
                .Select(rows => new { rows.Key.Id, rows.Key.ReturnDate, Total = rows.Sum(row => row.Subtotal + row.Tax), Tax = rows.Sum(row => row.Tax) })
                .ToListAsync(token);

            var periodWithholdings = db.ReceivedWithholdings.AsNoTracking()
                .Where(row => row.WithholdingDate >= from && row.WithholdingDate <= through);
            var withholdings = await (from withholding in periodWithholdings
                                      join sale in db.Sales.AsNoTracking() on withholding.SaleId equals sale.Id
                                      select new
                                      {
                                          Withholding = withholding,
                                          sale.Number,
                                          sale.Status,
                                          IdentificationType = sale.FiscalDocument == null ? null : sale.FiscalDocument.CustomerIdentificationType
                                      }).ToListAsync(token);
            var documents = new List<AtsSourceDocument>(sales.Count + returns.Count + withholdings.Count);
            foreach (var sale in sales)
            {
                var fiscal = sale.FiscalDocument;
                var issues = new List<AtsIssue>();
                if (fiscal is null)
                    issues.Add(sale.ElectronicStatus == "NotRequested"
                        ? new AtsIssue("ats_sale_manual_support_missing", "error", "Faltan los datos fiscales para clasificar el comprobante manual.")
                        : new AtsIssue("ats_sale_authorization_unverified", "error", "La simulación electrónica no acredita autorización tributaria."));
                else if (fiscal.EmissionType == "E")
                    issues.Add(new AtsIssue("ats_sale_authorization_unverified", "error", "La autorización electrónica ingresada aún requiere cotejo con el comprobante."));
                var code = AtsIdentificationCatalog.FindCode(EcuadorIdentificationSubject.Customer,
                    fiscal?.CustomerIdentificationType ?? sale.IdentificationType, sale.SaleDate);
                if (code is null)
                    issues.Add(new AtsIssue("ats_sale_identification_type_missing", "error", "El cliente no tiene un tipo de identificación aplicable al ATS."));
                if (sale.Subtotal + sale.TaxTotal != sale.Total)
                    issues.Add(new AtsIssue("ats_sale_totals_inconsistent", "error", "El subtotal más los impuestos no coincide con el total registrado."));
                documents.Add(new AtsSourceDocument("sale", sale.Id, sale.Number, sale.SaleDate, sale.Total, sale.TaxTotal, issues, code)
                {
                    SaleFiscalData = fiscal is null ? null : new AtsSaleFiscalData(fiscal.CustomerIdentificationNumber,
                        fiscal.DocumentType, fiscal.EmissionType, fiscal.Establishment, fiscal.RelatedParty, fiscal.NotSubjectBase,
                        fiscal.ZeroRateBase, fiscal.TaxedBase, fiscal.Vat, fiscal.PaymentMethodCodes),
                });
            }

            documents.AddRange(returns.Select(row => new AtsSourceDocument("saleReturn", row.Id, null, row.ReturnDate, row.Total,
                row.Tax, [new("ats_sale_return_support_missing", "error", "Falta un comprobante fiscal de la devolución que permita clasificarla.")])));
            foreach (var row in withholdings)
            {
                var withholding = row.Withholding;
                IReadOnlyList<AtsIssue> issues = row.Status == SaleStatus.Confirmed && row.IdentificationType is not null ? []
                    : [new("ats_sale_withholding_source_incomplete", "error", "La venta vinculada requiere un comprobante fiscal confirmado.")];
                var identificationCode = AtsIdentificationCatalog.FindCode(EcuadorIdentificationSubject.Customer,
                    row.IdentificationType, withholding.WithholdingDate);
                documents.Add(new AtsSourceDocument("saleWithholding", withholding.Id, row.Number, withholding.WithholdingDate,
                    withholding.IncomeTax + withholding.Vat, null, issues, identificationCode, withholding.IncomeTax, withholding.Vat, withholding.SaleId));
            }
            return documents;
        }, ct);
}
