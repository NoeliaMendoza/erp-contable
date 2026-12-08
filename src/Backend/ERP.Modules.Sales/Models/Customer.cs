using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Tributario.Identification;

namespace ERP.Modules.Sales.Models;

public sealed class Customer : ITenantOwned
{
    public const int IdentificationNumberMaxLength = 20;
    public const int NameMaxLength = 200;
    public const int EmailMaxLength = 320;
    public const int PhoneMaxLength = 30;
    public const int AddressMaxLength = 300;

    private Customer()
    {
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string IdentificationType { get; private set; } = string.Empty;
    public string IdentificationNumber { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public string? Address { get; private set; }
    public Guid? PriceListId { get; private set; }
    public bool IsActive { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }
    public Guid? UpdatedBy { get; private set; }

    public static Customer Create(Guid id, Guid tenantId, CustomerData data, DateTimeOffset nowUtc, Guid? userId)
    {
        var customer = new Customer
        {
            Id = id,
            TenantId = tenantId,
            IsActive = true,
            CreatedAtUtc = nowUtc,
            CreatedBy = userId,
        };
        customer.Apply(data, nowUtc, userId);
        return customer;
    }

    public void Update(CustomerData data, DateTimeOffset nowUtc, Guid? userId)
    {
        Apply(data, nowUtc, userId);
    }

    public void SetActive(bool isActive, DateTimeOffset nowUtc, Guid? userId)
    {
        IsActive = isActive;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = userId;
    }

    private void Apply(CustomerData data, DateTimeOffset nowUtc, Guid? userId)
    {
        var identification = EcuadorIdentificationCatalog.Validate(data.IdentificationType,
            data.IdentificationNumber, EcuadorIdentificationSubject.Customer);
        if (!identification.IsValid)
        {
            throw new DomainException("customer_identification_invalid", identification.Error!);
        }
        if (identification.NormalizedNumber.Length > IdentificationNumberMaxLength)
        {
            throw new DomainException("customer_identification_invalid",
                $"El número de identificación admite máximo {IdentificationNumberMaxLength} caracteres.");
        }

        IdentificationNumber = identification.NormalizedNumber;
        Name = NormalizeRequiredText(data.Name, NameMaxLength, "customer_name", "El nombre");
        Email = NormalizeOptionalText(data.Email, EmailMaxLength, "customer_email", "El email");
        Phone = NormalizeOptionalText(data.Phone, PhoneMaxLength, "customer_phone", "El teléfono");
        Address = NormalizeOptionalText(data.Address, AddressMaxLength, "customer_address", "La dirección");
        PriceListId = data.PriceListId == Guid.Empty ? null : data.PriceListId;
        IdentificationType = identification.SriCode;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = userId;
    }

    private static string NormalizeRequiredText(string? value, int maxLength, string code, string label)
    {
        var normalized = (value ?? string.Empty).Trim();
        if (normalized.Length == 0 || normalized.Length > maxLength)
        {
            throw new DomainException(code + "_invalid", $"{label} debe tener entre 1 y {maxLength} caracteres.");
        }
        return normalized;
    }

    private static string? NormalizeOptionalText(string? value, int maxLength, string code, string label)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrEmpty(normalized))
        {
            return null;
        }
        if (normalized.Length > maxLength)
        {
            throw new DomainException(code + "_invalid", $"{label} admite como máximo {maxLength} caracteres.");
        }
        return normalized;
    }
}

public sealed record CustomerData(
    string IdentificationType,
    string IdentificationNumber,
    string Name,
    string? Email,
    string? Phone,
    string? Address,
    Guid? PriceListId = null);
