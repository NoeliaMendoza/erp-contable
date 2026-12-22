using System.Globalization;

namespace ERP.BuildingBlocks.Domain;

/// <summary>
/// Numeración interna de documentos por empresa: prefijo de una letra, guion y seis dígitos
/// (V-000001 para ventas, C-000001 para compras). Los números de versiones anteriores, más
/// largos, no tienen este largo y no cuentan para el correlativo.
/// </summary>
public static class DocumentNumbers
{
    public const string SalePrefix = "V-";
    public const string PurchasePrefix = "C-";
    public const int Digits = 6;
    public const int Length = 2 + Digits;
    private const int MaxSequential = 999_999;

    /// <summary>Devuelve el número que sigue a <paramref name="last"/> (o el primero si no hay).</summary>
    public static string Next(string prefix, string? last)
    {
        var current = 0;
        if (last is not null)
        {
            if (last.Length != Length || !last.StartsWith(prefix, StringComparison.Ordinal)
                || !int.TryParse(last.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out current))
                throw new ArgumentException($"El número '{last}' no tiene el formato {prefix}{new string('0', Digits)}.", nameof(last));
        }
        if (current >= MaxSequential)
            throw new DomainException("document_number_exhausted", "La numeración de documentos llegó a su límite de seis dígitos.");
        return string.Create(CultureInfo.InvariantCulture, $"{prefix}{current + 1:D6}");
    }
}
