using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Sales.Dtos;
using ERP.Modules.Sales.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Sales.Services;

public sealed partial class SaleService
{
    public Task<IReadOnlyList<SaleReceivedWithholdingResponse>> ListReceivedWithholdingsAsync(Guid saleId, CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<SaleReceivedWithholdingResponse>>(async token =>
        {
            if (!await db.Sales.AnyAsync(row => row.Id == saleId, token))
                throw new NotFoundException("Venta", saleId);
            var rows = await db.ReceivedWithholdings.AsNoTracking().Where(row => row.SaleId == saleId)
                .OrderBy(row => row.WithholdingDate).ThenBy(row => row.Id).ToListAsync(token);
            return rows.Select(ToReceivedWithholdingResponse).ToArray();
        }, ct);

    public Task<SaleReceivedWithholdingResponse> RegisterReceivedWithholdingAsync(Guid saleId,
        RegisterReceivedWithholdingRequest request, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            await LockSaleCorrectionsAsync(saleId, token);
            var sale = await db.Sales.AsNoTracking().SingleOrDefaultAsync(row => row.Id == saleId, token)
                ?? throw new NotFoundException("Venta", saleId);
            var authorization = request.Authorization?.Trim() ?? string.Empty;
            if (authorization.Length is < 10 or > 49 || !authorization.All(char.IsAsciiDigit))
                throw new DomainException("sale_withholding_authorization_invalid", "Ingrese la autorización del comprobante de retención.");

            var previous = await db.ReceivedWithholdings.AsNoTracking().SingleOrDefaultAsync(
                row => row.SaleId == saleId && row.Authorization == authorization, token);
            if (previous is not null)
            {
                if (previous.WithholdingDate == request.WithholdingDate && previous.IncomeTax == request.IncomeTax && previous.Vat == request.Vat)
                    return ToReceivedWithholdingResponse(previous);
                throw new ConflictException("sale_withholding_authorization_conflict", "La autorización ya fue registrada para esta venta con otros datos.");
            }

            if (sale.Status != SaleStatus.Confirmed || request.WithholdingDate < sale.SaleDate)
                throw new DomainException("sale_withholding_date_invalid", "La retención requiere una venta confirmada y una fecha igual o posterior a la venta.");
            const decimal maxAmount = 999_999_999_999.99m;
            decimal[] amounts = [request.IncomeTax, request.Vat];
            if (amounts.Any(amount => amount < 0 || amount > maxAmount || decimal.Round(amount, 2) != amount) || amounts.Sum() == 0m)
                throw new DomainException("sale_withholding_amount_invalid", "Ingrese importes no negativos con hasta dos decimales y al menos una retención positiva.");

            var registered = db.ReceivedWithholdings.Where(row => row.SaleId == saleId);
            var registeredVat = await registered.SumAsync(row => row.Vat, token);
            var registeredIncomeTax = await registered.SumAsync(row => row.IncomeTax, token);
            if (registeredVat + request.Vat > sale.TaxTotal || registeredVat + registeredIncomeTax + amounts.Sum() > sale.Total)
                throw new DomainException("sale_withholding_exceeds_sale", "Las retenciones acumuladas superan el IVA o el total de la venta.");

            var record = SaleReceivedWithholding.Create(sale, request.WithholdingDate, authorization, request.IncomeTax, request.Vat,
                clock.GetUtcNow(), tenant.UserId);
            db.ReceivedWithholdings.Add(record);
            await db.SaveChangesAsync(token);
            return ToReceivedWithholdingResponse(record);
        }, ct);

    private static SaleReceivedWithholdingResponse ToReceivedWithholdingResponse(SaleReceivedWithholding row) =>
        new(row.Id, row.SaleId, row.WithholdingDate, row.Authorization, row.IncomeTax, row.Vat);
}
