using System.Globalization;
using System.Security.Cryptography;

namespace ERP.Tributario.Sri;

/// <summary>Generates SRI's 49-digit access key for offline electronic documents.</summary>
public sealed class SriAccessKeyGenerator(Func<int>? numericCode = null) : IAccessKeyGenerator
{
    private readonly Func<int> _numericCode = numericCode ?? (() => RandomNumberGenerator.GetInt32(100_000_000));

    public string Generate(EmitterReference emitter, ElectronicDocumentType type, DateOnly issueDate,
        long sequential, SriEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(emitter);
        if (emitter.TenantId == Guid.Empty || emitter.TaxpayerId == Guid.Empty)
        {
            throw new ArgumentException("La referencia del emisor requiere tenant y contribuyente.", nameof(emitter));
        }
        if (emitter.EstablishmentCode.Length != 3 || !DigitsOnly(emitter.EstablishmentCode)
            || emitter.EmissionPointCode.Length != 3 || !DigitsOnly(emitter.EmissionPointCode))
        {
            throw new ArgumentException("Establecimiento y punto de emisión deben tener tres dígitos.", nameof(emitter));
        }
        if (sequential is < 1 or > 999_999_999)
        {
            throw new ArgumentOutOfRangeException(nameof(sequential), "El secuencial debe caber en nueve dígitos.");
        }

        var documentCode = type switch
        {
            ElectronicDocumentType.Factura => "01",
            ElectronicDocumentType.NotaCredito => "04",
            ElectronicDocumentType.NotaDebito => "05",
            ElectronicDocumentType.GuiaRemision => "06",
            ElectronicDocumentType.ComprobanteRetencion => "07",
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
        if (!Enum.IsDefined(environment))
        {
            throw new ArgumentOutOfRangeException(nameof(environment));
        }

        var code = _numericCode();
        if (code is < 0 or > 99_999_999)
        {
            throw new InvalidOperationException("El código numérico debe tener hasta ocho dígitos.");
        }

        var body = string.Concat(
            issueDate.ToString("ddMMyyyy", CultureInfo.InvariantCulture),
            documentCode,
            ValidateRuc(emitter.Ruc),
            ((int)environment).ToString(CultureInfo.InvariantCulture),
            emitter.EstablishmentCode,
            emitter.EmissionPointCode,
            sequential.ToString("D9", CultureInfo.InvariantCulture),
            code.ToString("D8", CultureInfo.InvariantCulture),
            "1");
        return body + CalculateVerifier(body);
    }

    public static char CalculateVerifier(string first48Digits)
    {
        if (first48Digits.Length != 48 || !DigitsOnly(first48Digits))
        {
            throw new ArgumentException("El dígito verificador se calcula sobre 48 dígitos.", nameof(first48Digits));
        }

        var sum = 0;
        var factor = 2;
        for (var index = first48Digits.Length - 1; index >= 0; index--)
        {
            sum += (first48Digits[index] - '0') * factor;
            factor = factor == 7 ? 2 : factor + 1;
        }

        var verifier = 11 - sum % 11;
        return (verifier switch { 11 => 0, 10 => 1, _ => verifier }).ToString(CultureInfo.InvariantCulture)[0];
    }

    private static string ValidateRuc(string ruc)
    {
        if (ruc.Length != 13 || !DigitsOnly(ruc))
        {
            throw new ArgumentException("El RUC del emisor debe tener trece dígitos.", nameof(ruc));
        }
        return ruc;
    }

    private static bool DigitsOnly(string value) => value.All(char.IsAsciiDigit);
}
