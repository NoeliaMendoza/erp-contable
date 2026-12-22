using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;
using ERP.Frontend.Shell;

namespace ERP.Frontend.Modules.Platform.ViewModels;

/// <summary>
/// Inicio de sesión en Orvix y carga del perfil y de las empresas autorizadas.
/// </summary>
public sealed partial class LoginViewModel(
    IAuthenticationService auth, ErpApiClient api, SessionState session, PageFactory pages, string? notice = null)
    : ViewModelBase
{
    private CancellationTokenSource? _signIn;

    /// <summary>Aviso informativo (sesión expirada, inicio cancelado). Los errores van en <see cref="ViewModelBase.ErrorMessage"/>.</summary>
    [ObservableProperty]
    public partial string? Notice { get; set; } = notice;

    [ObservableProperty]
    public partial string Email { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;
    [ObservableProperty]
    public partial bool ShowPassword { get; set; }

    [RelayCommand]
    private async Task SignInAsync()
    {
        ErrorMessage = null;
        Notice = null;
        var email = Email.Trim();
        if (email.Length == 0 || Password.Length == 0)
        {
            ErrorMessage = "Ingrese su correo y su contraseña.";
            return;
        }

        ShowPassword = false;
        IsBusy = true;
        using var cts = new CancellationTokenSource();
        _signIn = cts;
        try
        {
            var signIn = auth.SignInAsync(email, Password, cts.Token);
            Password = string.Empty;
            var result = await signIn;
            cts.Token.ThrowIfCancellationRequested();
            if (result.Status == SignInStatus.Cancelled)
            {
                Notice = result.Message ?? "Inicio de sesión cancelado.";
                return;
            }

            if (!result.Succeeded)
            {
                ErrorMessage = result.Message ?? "No se pudo iniciar sesión.";
                return;
            }

            var profile = await api.GetMyProfileAsync(cts.Token);
            session.SignOut();
            session.SignIn(profile.Email);
            session.SetProfile(profile.DisplayName);

            var selection = pages.TenantSelection(profile);
            if (profile.Memberships.Count == 1 && await selection.TryEnterSelectedAsync(cts.Token))
            {
                return;
            }

            cts.Token.ThrowIfCancellationRequested();
            if (auth.IsAuthenticated)
                pages.Navigator.NavigateTo(selection);
        }
        catch (ApiException ex)
        {
            ErrorMessage = ex.Message;
            session.SignOut();
            await auth.SignOutAsync(CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            Notice = "Inicio de sesión cancelado.";
            session.SignOut();
            await auth.SignOutAsync(CancellationToken.None);
        }
        finally
        {
            _signIn = null;
            Password = string.Empty;
            IsBusy = false;
        }
    }

    /// <summary>Cancela el intento en curso.</summary>
    [RelayCommand]
    private void CancelSignIn() => _signIn?.Cancel();

    /// <summary>Muestra el formulario para que un emprendedor nuevo cree su cuenta y su empresa.</summary>
    [ObservableProperty]
    public partial bool IsRegistering { get; set; }

    [ObservableProperty]
    public partial string DisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CompanyName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Ruc { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string City { get; set; } = string.Empty;

    [RelayCommand]
    private void ShowRegister()
    {
        ErrorMessage = null;
        Notice = null;
        IsRegistering = true;
    }

    [RelayCommand]
    private void ShowSignIn()
    {
        ErrorMessage = null;
        Notice = null;
        IsRegistering = false;
    }

    /// <summary>Crea la cuenta y la empresa; si todo sale bien, entra de una vez con el correo y la contraseña elegidos.</summary>
    [RelayCommand]
    private async Task RegisterAsync()
    {
        ErrorMessage = null;
        Notice = null;
        if (DisplayName.Trim().Length == 0 || Email.Trim().Length == 0 || Password.Length == 0
            || CompanyName.Trim().Length == 0 || Ruc.Trim().Length == 0)
        {
            ErrorMessage = "Complete su nombre, correo, contraseña, el nombre de su empresa y el RUC.";
            return;
        }

        ShowPassword = false;
        IsBusy = true;
        try
        {
            var created = await api.RegisterAccountAsync(new RegisterAccount(DisplayName.Trim(), Email.Trim(), Password,
                CompanyName.Trim(), Ruc.Trim(), City.Trim().Length == 0 ? null : City.Trim()), CancellationToken.None);
            IsRegistering = false;
            DisplayName = CompanyName = Ruc = City = string.Empty;
            Notice = $"Su cuenta y la empresa {created.CompanyName} quedaron creadas. Entrando...";
        }
        catch (ApiException ex)
        {
            ErrorMessage = ex.Status == System.Net.HttpStatusCode.TooManyRequests
                ? "Se hicieron demasiados registros desde este equipo. Espere unos minutos e intente de nuevo."
                : ex.Message;
            return;
        }
        finally
        {
            IsBusy = false;
        }

        await SignInAsync();
    }
}

public sealed partial class TenantSelectionViewModel(
    IAuthenticationService auth, ErpApiClient api, SessionState session, PageFactory pages, MyProfile profile) : ViewModelBase
{
    public string AccountEmail { get; } = profile.Email;
    public IReadOnlyList<Membership> Memberships { get; } = profile.Memberships;
    public bool HasCompanies => Memberships.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EnterCommand))]
    public partial Membership? Selected { get; set; } = profile.Memberships.Count == 1 ? profile.Memberships[0] : null;

    private bool CanEnter() => Selected is not null;

    /// <summary>La API valida membresía y permisos de la empresa elegida (403 si no corresponde); aquí solo se selecciona.</summary>
    [RelayCommand(CanExecute = nameof(CanEnter))]
    private async Task EnterAsync() => await TryEnterSelectedAsync(CancellationToken.None);

    internal async Task<bool> TryEnterSelectedAsync(CancellationToken cancellationToken)
    {
        if (Selected is not { } selected || IsBusy)
            return false;

        var entered = false;
        await RunAsync(async () =>
        {
            session.SelectTenant(selected.TenantId, selected.TenantName);
            try
            {
                var current = await api.GetCurrentTenantAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                session.SetTenantDetails(current.MyPermissions, current.EnabledFeatures);
                pages.Navigator.NavigateTo(pages.Shell(current));
                entered = true;
            }
            finally
            {
                if (!entered)
                    session.ClearTenant();
            }
        });
        return entered;
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        if (IsBusy)
            return;

        await RunAsync(async () =>
        {
            session.SignOut();
            await auth.SignOutAsync(CancellationToken.None);
            pages.Navigator.NavigateTo(pages.Login("Sesión cerrada."));
        });
    }
}

/// <summary>Panel inicial: datos legales (RUC, establecimientos, puntos de emisión) y sucursales de la empresa activa.</summary>
public sealed partial class DashboardViewModel : ViewModelBase
{
    private readonly ErpApiClient _api;
    private readonly PageFactory _pages;

    public DashboardViewModel(ErpApiClient api, SessionState session, PageFactory pages, InventoryLiveRefresh? live = null)
    {
        _api = api;
        Live = live ?? new();
        _pages = pages;
        TenantName = session.TenantName ?? string.Empty;
        CanManageTenant = session.Can("platform.tenant.manage");
        CanManageTaxpayer = session.Can("platform.taxpayers.manage");
        CanReadAudit = session.Can("platform.audit.read");
        _ = LoadCommand.ExecuteAsync(null);
    }

    [ObservableProperty]
    public partial string TenantName { get; set; }

    public bool CanManageTenant { get; }

    /// <summary>Recarga la pantalla cuando el servidor avisa por WebSocket que cambió la empresa.</summary>
    public InventoryLiveRefresh Live { get; }

    internal Task RefreshLiveAsync(CancellationToken ct) => ct.IsCancellationRequested ? Task.CompletedTask : LoadCommand.ExecuteAsync(null);

    public bool CanManageTaxpayer { get; }
    public bool CanReadAudit { get; }

    public ObservableCollection<Taxpayer> Taxpayers { get; } = [];
    public ObservableCollection<Establishment> Establishments { get; } = [];
    public ObservableCollection<EmissionPoint> EmissionPoints { get; } = [];

    public ObservableCollection<AuditEntry> AuditEntries { get; } = [];

    /// <summary>Página visible de la auditoría (la API devuelve todos los eventos del filtro).</summary>
    public ClientPager<AuditEntry> AuditPage => _auditPage ??= new(AuditEntries, 15);
    private ClientPager<AuditEntry>? _auditPage;

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    [ObservableProperty]
    public partial string? AuditActionFilter { get; set; }

    [ObservableProperty]
    public partial string? AuditActorFilter { get; set; }

    [ObservableProperty]
    public partial string? AuditFromUtc { get; set; }

    [ObservableProperty]
    public partial string? AuditToUtc { get; set; }

    [ObservableProperty]
    public partial string TaxpayerLegalName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TaxpayerRuc { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? TaxpayerTradeName { get; set; }

    [ObservableProperty]
    public partial bool TaxpayerKeepsAccounting { get; set; }

    [ObservableProperty]
    public partial bool TaxpayerIsWithholdingAgent { get; set; }

    [ObservableProperty]
    public partial string? TaxpayerTaxRegimeCode { get; set; }

    [ObservableProperty]
    public partial Taxpayer? SelectedTaxpayer { get; set; }

    [ObservableProperty]
    public partial Establishment? SelectedEstablishment { get; set; }

    [ObservableProperty]
    public partial EmissionPoint? SelectedEmissionPoint { get; set; }

    [ObservableProperty]
    public partial string EstablishmentName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? EstablishmentAddress { get; set; }

    [ObservableProperty]
    public partial string EmissionPointDescription { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool EmissionPointIsActive { get; set; }

    [ObservableProperty]
    public partial string NewEstablishmentCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewEstablishmentName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewPointCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewPointDescription { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int BranchCount { get; set; }

    [RelayCommand]
    private void OpenUiGallery() => _pages.Navigator.NavigateTo(_pages.UiGallery());

    [RelayCommand]
    private Task SaveTenantNameAsync() => RunAsync(async () =>
    {
        var updated = await _api.UpdateTenantSettingsAsync(new UpdateTenantSettings(TenantName));
        TenantName = updated.Name;
        SuccessMessage = "Datos generales de la empresa guardados.";
    });

    [RelayCommand]
    private Task SaveTaxpayerAsync() => RunAsync(async () =>
    {
        var taxpayer = SelectedTaxpayer ?? throw new InvalidOperationException("Seleccione un contribuyente.");
        await _api.UpdateTaxpayerAsync(taxpayer.Id, new UpdateTaxpayer(TaxpayerRuc, TaxpayerLegalName, TaxpayerTradeName,
            TaxpayerKeepsAccounting, TaxpayerIsWithholdingAgent, taxpayer.SpecialTaxpayerResolution, TaxpayerTaxRegimeCode));
        SuccessMessage = "Datos tributarios guardados.";
        await LoadAsync();
    });

    [RelayCommand]
    private Task CreateEstablishmentAsync() => RunAsync(async () =>
    {
        var taxpayer = SelectedTaxpayer ?? throw new InvalidOperationException("Seleccione un contribuyente.");
        await _api.CreateEstablishmentAsync(new CreateEstablishment(taxpayer.Id, null, NewEstablishmentCode.Trim(), NewEstablishmentName.Trim(), null));
        NewEstablishmentCode = string.Empty;
        NewEstablishmentName = string.Empty;
        SuccessMessage = "Establecimiento creado.";
        await LoadAsync();
    });

    [RelayCommand]
    private Task CreateEmissionPointAsync() => RunAsync(async () =>
    {
        var establishment = SelectedEstablishment ?? throw new InvalidOperationException("Seleccione un establecimiento.");
        await _api.CreateEmissionPointAsync(new CreateEmissionPoint(establishment.Id, NewPointCode.Trim(), NewPointDescription.Trim()));
        NewPointCode = string.Empty;
        NewPointDescription = string.Empty;
        SuccessMessage = "Punto de emisión creado.";
        await LoadAsync();
    });

    [RelayCommand]
    private Task LoadAuditAsync()
    {
        // Fechas como dd/mm/aaaa (también ISO); el «hasta» incluye todo ese día.
        var fromOk = TryParseAuditDate(AuditFromUtc, endOfDay: false, out var from);
        var toOk = TryParseAuditDate(AuditToUtc, endOfDay: true, out var to);
        AuditFilterError = !fromOk || !toOk
            ? "Escriba las fechas como día/mes/año, por ejemplo 21/12/2026, o déjelas vacías."
            : from is { } f && to is { } t && f > t ? "La fecha «Desde» no puede ser posterior a «Hasta»." : null;
        if (AuditFilterError is not null)
        {
            return Task.CompletedTask;
        }

        // El usuario se filtra por correo (o por su identificador); la acción, por su texto en español o su código.
        var actorText = AuditActorFilter?.Trim();
        Guid? actor = Guid.TryParse(actorText, out var userId) ? userId : null;
        var actionText = AuditActionFilter?.Trim();
        var actionCode = actionText is { Length: > 0 } && actionText.Contains('.', StringComparison.Ordinal) ? actionText : null;
        return RunAsync(async () =>
        {
            var entries = await _api.GetAuditAsync(from, to, actor, actionCode);
            AuditEntries.Clear();
            foreach (var entry in entries)
            {
                if (actor is null && !string.IsNullOrEmpty(actorText)
                    && !(entry.ActorEmail ?? string.Empty).Contains(actorText, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (actionCode is null && !string.IsNullOrEmpty(actionText)
                    && !entry.ActionText.Contains(actionText, StringComparison.CurrentCultureIgnoreCase))
                    continue;
                AuditEntries.Add(entry);
            }
        });
    }

    [ObservableProperty]
    public partial string? AuditFilterError { get; set; }

    internal static bool TryParseAuditDate(string? text, bool endOfDay, out DateTimeOffset? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        var trimmed = text.Trim();
        string[] formats = ["d/M/yyyy", "dd/MM/yyyy", "yyyy-MM-dd"];
        if (DateTime.TryParseExact(trimmed, formats, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var day))
        {
            var local = endOfDay ? day.Date.AddDays(1).AddTicks(-1) : day.Date;
            value = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
            return true;
        }
        if (DateTimeOffset.TryParse(trimmed, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var exact))
        {
            value = exact;
            return true;
        }
        return false;
    }

    [RelayCommand]
    private Task ToggleEstablishmentAsync(Establishment establishment) => RunAsync(async () =>
    {
        await _api.UpdateEstablishmentAsync(establishment.Id,
            new UpdateEstablishment(establishment.BranchId, establishment.Name, establishment.Address, !establishment.IsActive));
        SuccessMessage = $"Establecimiento {establishment.Code} actualizado.";
        await LoadAsync();
    });

    [RelayCommand]
    private Task SaveEstablishmentAsync() => RunAsync(async () =>
    {
        var establishment = SelectedEstablishment ?? throw new InvalidOperationException("Seleccione un establecimiento.");
        await _api.UpdateEstablishmentAsync(establishment.Id,
            new UpdateEstablishment(establishment.BranchId, EstablishmentName, EstablishmentAddress, establishment.IsActive));
        SuccessMessage = "Establecimiento guardado.";
        await LoadAsync();
    });

    [RelayCommand]
    private Task ToggleEmissionPointAsync(EmissionPoint point) => RunAsync(async () =>
    {
        await _api.UpdateEmissionPointAsync(point.Id, new UpdateEmissionPoint(point.Description, !point.IsActive));
        SuccessMessage = $"Punto de emisión {point.Code} actualizado.";
        await LoadAsync();
    });

    [RelayCommand]
    private Task SaveEmissionPointAsync() => RunAsync(async () =>
    {
        var point = SelectedEmissionPoint ?? throw new InvalidOperationException("Seleccione un punto de emisión.");
        await _api.UpdateEmissionPointAsync(point.Id, new UpdateEmissionPoint(EmissionPointDescription, EmissionPointIsActive));
        SuccessMessage = "Punto de emisión guardado.";
        await LoadAsync();
    });

    partial void OnSelectedTaxpayerChanged(Taxpayer? value)
    {
        if (value is null) return;
        TaxpayerRuc = value.Ruc;
        TaxpayerLegalName = value.LegalName;
        TaxpayerTradeName = value.TradeName;
        TaxpayerKeepsAccounting = value.KeepsAccounting;
        TaxpayerIsWithholdingAgent = value.IsWithholdingAgent;
        TaxpayerTaxRegimeCode = value.TaxRegimeCode;
    }

    partial void OnSelectedEstablishmentChanged(Establishment? value)
    {
        if (value is null) return;
        EstablishmentName = value.Name;
        EstablishmentAddress = value.Address;
    }

    partial void OnSelectedEmissionPointChanged(EmissionPoint? value)
    {
        if (value is null) return;
        EmissionPointDescription = value.Description;
        EmissionPointIsActive = value.IsActive;
    }

    [RelayCommand]
    private Task LoadAsync() => RunAsync(async () =>
    {
        var taxpayers = await _api.GetTaxpayersAsync();
        var branches = await _api.GetBranchesAsync();
        Taxpayers.Clear();
        foreach (var taxpayer in taxpayers)
        {
            Taxpayers.Add(taxpayer);
        }

        SelectedTaxpayer = Taxpayers.FirstOrDefault(t => t.Id == SelectedTaxpayer?.Id) ?? Taxpayers.FirstOrDefault();
        Establishments.Clear();
        EmissionPoints.Clear();
        foreach (var taxpayer in Taxpayers)
        {
            foreach (var establishment in taxpayer.Establishments)
            {
                Establishments.Add(establishment);
                foreach (var point in establishment.EmissionPoints) EmissionPoints.Add(point);
            }
        }
        SelectedEstablishment = Establishments.FirstOrDefault(e => e.Id == SelectedEstablishment?.Id) ?? Establishments.FirstOrDefault();
        SelectedEmissionPoint = EmissionPoints.FirstOrDefault(p => p.Id == SelectedEmissionPoint?.Id) ?? EmissionPoints.FirstOrDefault();

        BranchCount = branches.Count;
        if (CanReadAudit)
        {
            var entries = await _api.GetAuditAsync(null, null, null, null);
            AuditEntries.Clear();
            foreach (var entry in entries) AuditEntries.Add(entry);
        }

    });
}

public sealed partial class BranchesViewModel : ViewModelBase
{
    private readonly ErpApiClient _api;

    public BranchesViewModel(ErpApiClient api, SessionState session, InventoryLiveRefresh? live = null)
    {
        Live = live ?? new();
        _api = api;
        CanManage = session.Can("platform.branches.manage");
        _ = LoadCommand.ExecuteAsync(null);
    }

    /// <summary>Recarga la pantalla cuando el servidor avisa por WebSocket que cambió la empresa.</summary>
    public InventoryLiveRefresh Live { get; }

    internal Task RefreshLiveAsync(CancellationToken ct) => ct.IsCancellationRequested ? Task.CompletedTask : LoadCommand.ExecuteAsync(null);

    /// <summary>Solo UX: la API rechaza la creación si el usuario no tiene el permiso.</summary>
    public bool CanManage { get; }

    public ObservableCollection<Branch> Branches { get; } = [];

    public ClientPager<Branch> BranchesPage => _branchesPage ??= new(Branches, 15);
    private ClientPager<Branch>? _branchesPage;

    [ObservableProperty]
    public partial string NewCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? NewCity { get; set; }

    [ObservableProperty]
    public partial string? NewCodeError { get; set; }

    [ObservableProperty]
    public partial string? NewNameError { get; set; }

    [ObservableProperty]
    public partial bool HasBranches { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsEmpty = false;
        SuccessMessage = null;
        await RunAsync(async () =>
        {
            var branches = await _api.GetBranchesAsync();
            Branches.Clear();
            foreach (var branch in branches)
            {
                Branches.Add(branch);
            }

            HasBranches = Branches.Count > 0;
            IsEmpty = !HasBranches;
        });

        if (ErrorMessage is not null)
        {
            IsEmpty = false;
        }
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (IsBusy)
        {
            return;
        }

        SuccessMessage = null;
        ErrorMessage = null;
        if (!ValidateForm())
        {
            return;
        }

        await RunAsync(async () =>
        {
            var created = await _api.CreateBranchAsync(new CreateBranch(NewCode.Trim(), NewName.Trim(), null, NewCity?.Trim()));
            Branches.Add(created);
            SuccessMessage = $"Sucursal {created.Code} creada.";
            NewCode = string.Empty;
            NewName = string.Empty;
            NewCity = null;
            HasBranches = true;
            IsEmpty = false;
        });
    }

    [RelayCommand]
    private Task ToggleStatusAsync(Branch branch) => RunAsync(async () =>
    {
        var updated = await _api.SetBranchStatusAsync(branch.Id, !branch.IsActive);
        var index = Branches.IndexOf(branch);
        if (index >= 0) Branches[index] = updated;
        SuccessMessage = updated.IsActive ? $"Sucursal {updated.Code} activada." : $"Sucursal {updated.Code} suspendida.";
    });

    partial void OnNewCodeChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            NewCodeError = null;
        }
    }

    partial void OnNewNameChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            NewNameError = null;
        }
    }

    private bool ValidateForm()
    {
        NewCodeError = string.IsNullOrWhiteSpace(NewCode) ? "Escriba el código de la sucursal." : null;
        NewNameError = string.IsNullOrWhiteSpace(NewName) ? "Escriba el nombre de la sucursal." : null;
        return NewCodeError is null && NewNameError is null;
    }

}
