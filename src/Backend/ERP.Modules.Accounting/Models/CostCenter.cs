using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Accounting.Models;

/// <summary>Centro por empresa; la baja es lógica para conservar su histórico contable.</summary>
public sealed class CostCenter : ITenantOwned
{
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public bool IsActive { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }
    public Guid? UpdatedBy { get; private set; }

    public static CostCenter Create(Guid tenantId, string code, string name, DateTimeOffset now, Guid? actor)
    {
        var center = new CostCenter
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            IsActive = true,
            CreatedAtUtc = now,
            CreatedBy = actor,
        };
        center.Apply(code, name);
        return center;
    }

    public void Update(string code, string name, DateTimeOffset now, Guid? actor)
    {
        Apply(code, name);
        UpdatedAtUtc = now;
        UpdatedBy = actor;
    }

    public void SetActive(bool active, DateTimeOffset now, Guid? actor)
    {
        IsActive = active;
        UpdatedAtUtc = now;
        UpdatedBy = actor;
    }

    private void Apply(string code, string name)
    {
        var normalized = (code ?? string.Empty).Trim().ToUpperInvariant();
        var label = (name ?? string.Empty).Trim();
        if (normalized.Length is 0 or > 40 || !normalized.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            throw new DomainException("cost_center_code_invalid", "El código admite de 1 a 40 letras, números, puntos, guiones o guiones bajos.");
        }

        if (label.Length is 0 or > 160)
        {
            throw new DomainException("cost_center_name_invalid", "Indique un nombre de 1 a 160 caracteres.");
        }

        Code = normalized;
        Name = label;
    }
}
