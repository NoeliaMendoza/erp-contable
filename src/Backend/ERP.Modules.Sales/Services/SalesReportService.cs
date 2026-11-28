using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Sales.Data;
using ERP.Modules.Sales.Dtos;
using ERP.Modules.Sales.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Sales.Services;

/// <summary>Consultas de solo lectura que Ventas publica para el dashboard y los reportes de Reporting.</summary>
public sealed class SalesReportService(SalesDbContext db, TimeProvider clock)
{
    public Task<SalesReportResponse> GetAsync(DateOnly? from, DateOnly? to, PageRequest page, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var rangeTo = to ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            var rangeFrom = from ?? rangeTo.AddDays(-30);
            if (rangeFrom > rangeTo)
            {
                throw new DomainException("sales_report_range_invalid", "La fecha inicial no puede ser posterior a la fecha final.");
            }

            var query = db.Sales.AsNoTracking()
                .Where(s => s.Status == SaleStatus.Confirmed
                    && s.SaleDate >= rangeFrom
                    && s.SaleDate <= rangeTo);

            var summary = await query
                .GroupBy(_ => 1)
                .Select(group => new SalesReportSummary(
                    group.Count(),
                    group.Sum(s => s.Subtotal),
                    group.Sum(s => s.TaxTotal),
                    group.Sum(s => s.Total)))
                .SingleOrDefaultAsync(ct)
                ?? new SalesReportSummary(0, 0m, 0m, 0m);

            var rows = await query
                .OrderByDescending(s => s.SaleDate)
                .ThenByDescending(s => s.CreatedAtUtc)
                .ThenByDescending(s => s.Id)
                .Skip(page.Skip)
                .Take(page.SafePageSize)
                .Select(s => new SalesReportItem(
                    s.Id, s.Number, s.CustomerName, s.SaleDate, s.Status.ToString(),
                    s.Subtotal, s.TaxTotal, s.Total))
                .ToListAsync(ct);

            return new SalesReportResponse(
                rangeFrom,
                rangeTo,
                summary,
                new PagedResult<SalesReportItem>(rows, summary.Count, page.SafePage, page.SafePageSize));
        }, cancellationToken);
}
