using ERP.BuildingBlocks.Domain;
using ERP.Modules.Accounting.Contracts;

namespace ERP.Modules.Inventory.Models;

public static class ProductionRules
{
    public static decimal Quantity(decimal value, bool allowZero = false)
    {
        if (value < 0m || (!allowZero && value == 0m) || value >= PhysicalCount.MaxQuantity || decimal.Round(value, 4) != value)
        { throw new DomainException("production_quantity_invalid", "Indique cantidades válidas con hasta cuatro decimales y menos de 14 enteros."); }
        return value;
    }

    public static decimal Money(decimal value)
    {
        if (value < 0m || value >= 10000000000000000m || decimal.Round(value, 2) != value)
        { throw new DomainException("production_cost_invalid", "Indique un costo no negativo con hasta 16 enteros y dos decimales."); }
        return value;
    }

    public static string Code(string? value)
    {
        var code = (value ?? string.Empty).Trim().ToUpperInvariant();
        if (code.Length is 0 or > 40 || !code.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
        { throw new DomainException("production_code_invalid", "El código admite 1 a 40 letras, números, puntos y guiones."); }
        return code;
    }

    public static string Text(string? value, int maximum = 160)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0 || text.Length > maximum)
        { throw new DomainException("production_text_invalid", $"Indique un texto de 1 a {maximum} caracteres."); }
        return text;
    }

    public static ProductionAccounts Accounts(ProductionAccounts? accounts)
    {
        if (accounts is null) { throw new DomainException("production_account_not_configured", "Configure las cuentas de producción."); }
        return new(Code(accounts.Materials), Code(accounts.FinishedGoods), string.IsNullOrWhiteSpace(accounts.Overhead) ? null : Code(accounts.Overhead));
    }

    public static decimal Expected(decimal netQuantity, decimal output, decimal yield, decimal waste)
    {
        try { return Quantity(decimal.Round(netQuantity * (output / yield) / (1m - waste / 100m), 4, MidpointRounding.AwayFromZero)); }
        catch (OverflowException) { throw new DomainException("production_quantity_invalid", "La receta y su escala exceden el rango permitido."); }
    }

    public static decimal ScaledOverhead(decimal cost, decimal quantity, decimal yield)
    {
        try { return Money(StockBalance.RoundAmount(cost * (quantity / yield))); }
        catch (OverflowException) { throw new DomainException("production_cost_invalid", "El costo previsto excede el rango permitido."); }
    }

    public static void Date(DateOnly date)
    {
        if (date.Year is < 2000 or > 2100) { throw new DomainException("production_date_invalid", "Indique una fecha entre 2000 y 2100."); }
    }
}
