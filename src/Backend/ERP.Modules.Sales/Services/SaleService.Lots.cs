using System.Text.Json;
using ERP.BuildingBlocks.Domain;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Sales.Models;

namespace ERP.Modules.Sales.Services;

public sealed partial class SaleService
{
    private sealed record SaleLotAllocation(Guid ProductId, string LotCode, decimal Quantity);

    private static void CaptureSaleLots(Sale sale, List<StockDemandItem> demands, InventoryMovementResult movement)
    {
        if (movement.Lines is null)
            return;

        var byLine = new Dictionary<Guid, List<SaleLotAllocation>>();
        foreach (var moved in movement.Lines.Where(line => line.Lots.Count > 0))
        {
            var available = moved.Lots
                .Select(lot => new SaleLotAllocation(moved.ProductId, lot.LotCode, lot.Quantity)).ToArray();
            var used = available.ToDictionary(lot => lot.LotCode, _ => 0m, StringComparer.Ordinal);
            foreach (var demand in demands.Where(item => item.ProductId == moved.ProductId))
            {
                if (!byLine.TryGetValue(demand.SaleLineId, out var assigned))
                {
                    assigned = [];
                    byLine.Add(demand.SaleLineId, assigned);
                }

                var pending = available.Select(lot => lot with { Quantity = lot.Quantity - used[lot.LotCode] });
                foreach (var allocation in TakeLots(pending, demand.Quantity))
                {
                    assigned.Add(allocation);
                    used[allocation.LotCode] += allocation.Quantity;
                }
            }
        }

        foreach (var line in sale.Lines.Where(line => byLine.ContainsKey(line.Id)))
            line.LotAllocationsJson = JsonSerializer.Serialize(byLine[line.Id]);
    }

    private static SaleLotAllocation[] ReadLots(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<SaleLotAllocation[]>(json) ?? [];

    private static List<SaleLotAllocation> TakeLots(IEnumerable<SaleLotAllocation> available, decimal quantity)
    {
        var allocations = new List<SaleLotAllocation>();
        foreach (var lot in available)
        {
            var take = Math.Min(lot.Quantity, quantity);
            if (take <= 0m)
                continue;

            allocations.Add(lot with { Quantity = take });
            quantity -= take;
            if (quantity == 0m)
                return allocations;
        }

        throw new DomainException("sale_lot_history_insufficient", "La cantidad supera el saldo pendiente de los lotes de la línea original.");
    }

    private static List<SaleLotAllocation> AllocateReturnLots(Guid productId, decimal quantity,
        IReadOnlyList<SaleLotAllocation> original, IReadOnlyList<SaleLotAllocation> previouslyReturned,
        InventoryLotAllocation[]? requested)
    {
        var prior = previouslyReturned.Where(lot => lot.ProductId == productId)
            .GroupBy(lot => lot.LotCode).ToDictionary(group => group.Key, group => group.Sum(lot => lot.Quantity), StringComparer.Ordinal);
        var pending = original.Where(lot => lot.ProductId == productId)
            .Select(lot => lot with { Quantity = lot.Quantity - prior.GetValueOrDefault(lot.LotCode) }).ToArray();
        if (requested is not { Length: > 0 })
            return TakeLots(pending, quantity);

        var selected = NormalizeReturnLots(productId, requested);
        var byCode = pending.ToDictionary(lot => lot.LotCode, lot => lot.Quantity, StringComparer.Ordinal);
        if (selected.Sum(lot => lot.Quantity) != quantity
            || selected.Any(lot => lot.Quantity > byCode.GetValueOrDefault(lot.LotCode)))
        {
            throw new DomainException("sale_return_lot_unavailable", "Seleccione lotes de esta línea con saldo suficiente para la devolución.");
        }

        return selected;
    }

    private static List<SaleLotAllocation> NormalizeReturnLots(Guid productId, InventoryLotAllocation[] requested)
    {
        var selected = requested.Select(lot => new SaleLotAllocation(productId,
            (lot.LotCode ?? string.Empty).Trim().ToUpperInvariant(), lot.Quantity)).ToList();
        if (selected.Any(lot => lot.LotCode.Length == 0 || lot.Quantity <= 0m || decimal.Round(lot.Quantity, 4) != lot.Quantity)
            || selected.Select(lot => lot.LotCode).Distinct(StringComparer.Ordinal).Count() != selected.Count)
        {
            throw new DomainException("sale_return_lot_invalid", "Indique códigos de lote únicos y cantidades positivas con hasta 4 decimales.");
        }

        return selected;
    }
}
