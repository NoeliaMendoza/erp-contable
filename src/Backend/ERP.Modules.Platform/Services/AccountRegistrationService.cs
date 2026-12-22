using System.Net.Mail;
using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Security;
using ERP.Infrastructure.Tenancy;
using ERP.Modules.Platform.Data;
using ERP.Modules.Platform.Models;
using ERP.Tributario.Identification;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ERP.Modules.Platform.Services;

/// <summary>Datos que llena una persona nueva para crear su cuenta y su empresa.</summary>
public sealed record AccountRegistration(
    string? DisplayName, string? Email, string? Password, string? CompanyName, string? Ruc, string? City);

/// <summary>Resultado del registro: la persona y la empresa que se crearon.</summary>
public sealed record AccountRegistrationResult(Guid UserId, Guid TenantId, string Email, string CompanyName);

/// <summary>
/// Alta de un emprendedor nuevo: crea su cuenta, su empresa y lo deja como administrador de ella.
/// La empresa queda lista para trabajar: contribuyente con su RUC, sucursal matriz, establecimiento 001 con punto de
/// emisión 001 y los roles «Administrador» (todos los permisos) y «Consulta» (solo lectura).
/// Después, ese administrador invita a su personal desde Usuarios y roles.
/// </summary>
public sealed class AccountRegistrationService(
    PlatformDbContext db,
    TenantSession session,
    AuthDbContext auth,
    UserManager<ErpIdentityUser> users,
    IEnumerable<IPermissionProvider> permissions,
    TimeProvider clock)
{
    /// <summary>Módulos que se habilitan a toda empresa nueva.</summary>
    internal static readonly string[] Features =
        ["platform", "payroll", "accounting", "sales", "purchases", "inventory", "reporting"];

    public async Task<AccountRegistrationResult> RegisterAsync(AccountRegistration input, CancellationToken ct)
    {
        var (name, email, password, company, ruc, city) = Validate(input);

        if (await users.FindByEmailAsync(email) is not null
            || await db.Users.AsNoTracking().AnyAsync(u => u.Email == email, ct))
        {
            throw new ConflictException("email_taken",
                "Ya existe una cuenta con ese correo. Inicie sesión o use otro correo.");
        }

        var userId = Guid.CreateVersion7();
        var tenantId = Guid.CreateVersion7();
        var identity = new ErpIdentityUser(userId, email);
        foreach (var validator in users.PasswordValidators)
        {
            var check = await validator.ValidateAsync(users, identity, password);
            if (!check.Succeeded)
            {
                throw new DomainException("password_weak", "La contraseña debe tener al menos 10 caracteres, con mayúsculas, minúsculas y números.");
            }
        }

        // Todo va en una sola transacción: persona, credencial y empresa quedan juntas o no queda nada a medias.
        // La seguridad por empresa (RLS) solo deja escribir filas de la empresa activa: se activa la empresa nueva.
        session.SetUser(userId);
        session.SetCandidateTenant(tenantId);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        AddCompany(userId, tenantId, name, email, company, ruc, city);
        await db.SaveChangesAsync(ct);

        auth.Database.SetDbConnection(db.Database.GetDbConnection(), contextOwnsConnection: false);
        await auth.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
        var created = await users.CreateAsync(identity, password);
        if (!created.Succeeded)
        {
            throw new DomainException("account_not_created", "No se pudo crear la cuenta. Revise los datos e intente de nuevo.");
        }

        await tx.CommitAsync(ct);
        return new AccountRegistrationResult(userId, tenantId, email, company);
    }

    private void AddCompany(Guid userId, Guid tenantId, string name, string email, string company, string ruc, string city)
    {
        var now = clock.GetUtcNow();
        db.Users.Add(AppUser.Create(userId, email, name, now));
        db.Tenants.Add(Tenant.Create(tenantId, company, now));
        foreach (var feature in Features)
        {
            db.TenantFeatures.Add(TenantFeature.Create(tenantId, feature, isEnabled: true));
        }

        var codes = permissions.SelectMany(p => p.GetPermissions()).Select(p => p.Code).Distinct(StringComparer.Ordinal).ToList();
        var admin = Role.Create(Guid.CreateVersion7(), tenantId, "Administrador", isSystem: true);
        var readOnly = Role.Create(Guid.CreateVersion7(), tenantId, "Consulta", isSystem: true);
        db.Roles.AddRange(admin, readOnly);
        foreach (var code in codes)
        {
            db.RolePermissions.Add(RolePermission.Create(tenantId, admin.Id, code));
            if (code.EndsWith(".read", StringComparison.Ordinal))
            {
                db.RolePermissions.Add(RolePermission.Create(tenantId, readOnly.Id, code));
            }
        }

        var branch = Branch.Create(Guid.CreateVersion7(), tenantId, "MATRIZ", "Matriz", null, city, now, userId);
        db.Branches.Add(branch);
        var taxpayer = Taxpayer.Create(Guid.CreateVersion7(), tenantId, ruc, company, company, keepsAccounting: true,
            specialTaxpayerResolution: null, isWithholdingAgent: false, taxRegimeCode: null,
            validFrom: DateOnly.FromDateTime(now.UtcDateTime));
        db.Taxpayers.Add(taxpayer);
        var establishment = Establishment.Create(Guid.CreateVersion7(), tenantId, taxpayer.Id, branch.Id, "001", "Matriz", null);
        db.Establishments.Add(establishment);
        db.EmissionPoints.Add(EmissionPoint.Create(Guid.CreateVersion7(), tenantId, establishment.Id, "001", "Caja principal"));

        var membership = TenantMembership.Create(Guid.CreateVersion7(), tenantId, userId, now);
        db.Memberships.Add(membership);
        db.MembershipRoles.Add(MembershipRole.Create(tenantId, membership.Id, admin.Id));
    }

    /// <summary>Revisa cada dato y devuelve un mensaje que dice cómo corregirlo.</summary>
    internal static (string Name, string Email, string Password, string Company, string Ruc, string City) Validate(AccountRegistration input)
    {
        var name = input.DisplayName?.Trim() ?? string.Empty;
        if (name.Length is < 3 or > 120)
        {
            throw new DomainException("name_invalid", "Escriba su nombre y apellido.");
        }

        var email = AppUser.NormalizeEmail(input.Email ?? string.Empty);
        if (email.Length is 0 or > 256 || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email
            || !email.Contains('.', StringComparison.Ordinal))
        {
            throw new DomainException("email_invalid", "Escriba un correo válido, por ejemplo nombre@empresa.com.");
        }

        var password = input.Password ?? string.Empty;
        if (password.Length is < 10 or > 128)
        {
            throw new DomainException("password_weak", "La contraseña debe tener al menos 10 caracteres, con mayúsculas, minúsculas y números.");
        }

        var company = input.CompanyName?.Trim() ?? string.Empty;
        if (company.Length is < 3 or > 150)
        {
            throw new DomainException("company_invalid", "Escriba el nombre de su empresa o negocio.");
        }

        var ruc = new string((input.Ruc ?? string.Empty).Where(char.IsDigit).ToArray());
        var rucCheck = EcuadorIdValidator.ValidateRuc(ruc);
        if (!rucCheck.IsValid)
        {
            throw new DomainException("ruc_invalid", "El RUC no es válido: debe tener 13 dígitos y terminar en 001.");
        }

        var city = input.City?.Trim() ?? string.Empty;
        if (city.Length > 80)
        {
            throw new DomainException("city_invalid", "La ciudad es demasiado larga.");
        }

        return (name, email, password, company, ruc, city.Length == 0 ? "Santo Domingo" : city);
    }
}
