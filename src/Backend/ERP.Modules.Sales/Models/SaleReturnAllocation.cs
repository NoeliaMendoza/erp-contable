using ERP.BuildingBlocks.Domain;

namespace ERP.Modules.Sales.Models;

internal sealed record SaleReturnAllocation(decimal Quantity, decimal Subtotal, decimal Tax, decimal Discount)
{
    public decimal Total => Subtotal + Tax;
    public decimal GrossSubtotal => Subtotal + Discount;

    /// <summary>Distribuye los importes históricos por cantidad acumulada para conservar el último centavo.</summary>
    public static SaleReturnAllocation Calculate(SaleLine original, decimal previouslyReturned, decimal quantity)
    {
        if (previouslyReturned < 0m || decimal.Round(previouslyReturned, 4) != previouslyReturned
            || quantity <= 0m || decimal.Round(quantity, 4) != quantity)
        {
            throw new DomainException("sale_return_quantity_invalid", "La devolución requiere cantidades válidas con hasta cuatro decimales.");
        }

        var cumulativeQuantity = previouslyReturned + quantity;
        if (cumulativeQuantity > original.Quantity)
        {
            throw new DomainException("sale_return_quantity_exceeded", "La cantidad supera lo pendiente por devolver en la línea original.");
        }

        // Se prorratean base neta, impuesto y descuento. El bruto se reconstruye como base + descuento
        // para que la base nunca sea negativa por redondear el bruto y el descuento de forma independiente.
        return new SaleReturnAllocation(quantity,
            Allocate(original.LineTotal - original.TaxAmount, original.Quantity, previouslyReturned, cumulativeQuantity),
            Allocate(original.TaxAmount, original.Quantity, previouslyReturned, cumulativeQuantity),
            Allocate(original.Discount, original.Quantity, previouslyReturned, cumulativeQuantity));
    }

    private static decimal Allocate(decimal total, decimal originalQuantity, decimal previous, decimal cumulative) =>
        Round(total * (cumulative / originalQuantity)) - Round(total * (previous / originalQuantity));

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
