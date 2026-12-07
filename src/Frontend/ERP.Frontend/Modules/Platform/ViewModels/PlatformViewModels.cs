using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;
using ERP.Frontend.Shell;

namespace ERP.Frontend.Modules.Platform.ViewModels;

/// <summary>
/// Inicio de sesión real (PLAT-01): abre el navegador del sistema (OIDC Authorization Code + PKCE) y, al volver,
/// carga el perfil y las empresas autorizadas. La aplicación nunca ve ni guarda la contraseña.
/// </summary>
public sealed partial class LoginViewModel(
    IAuthenticationService auth, ErpApiClient api, SessionState session, PageFactory pages, Uri apiBaseUrl, string? notice = null)
    : ViewModelBase
{
    private CancellationTokenSource? _signIn;

    public string ApiBaseUrl { get; } = apiBaseUrl.ToString();

    /// <summary>Aviso informativo (sesión expirada, inicio cancelado). Los errores van en <see cref="ViewModelBase.ErrorMessage"/>.</summary>
    [ObservableProperty]
    public partial string? Notice { get; set; } = notice;

    /// <summary>El navegador está abierto esperando que el usuario ingrese sus credenciales.</summary>
    [ObservableProperty]
    public partial bool IsWaitingForBrowser { get; set; }

    [RelayCommand]
    private async Task SignInAsync()
    {
        ErrorMessage = null;
        Notice = null;
        IsBusy = true;
        IsWaitingForBrowser = true;
        using var cts = new CancellationTokenSource();
        _signIn = cts;
        try
        {
            var result = await auth.SignInAsync(cts.Token);
            IsWaitingForBrowser = false;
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

            if (profile.Memberships.Count == 0)
            {
                ErrorMessage = "El usuario no pertenece a ninguna empresa activa.";
                await auth.SignOutAsync(CancellationToken.None);
                return;
            }

            pages.Navigator.NavigateTo(pages.TenantSelection(profile));
        }
        catch (ApiException ex)
        {
            ErrorMessage = ex.Message;
            await auth.SignOutAsync(CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            Notice = "Inicio de sesión cancelado.";
        }
        finally
        {
            _signIn = null;
            IsWaitingForBrowser = false;
            IsBusy = false;
        }
    }

    /// <summary>Deja de esperar al navegador (el usuario cerró la pestaña o cambió de opinión).</summary>
    [RelayCommand]
    private void CancelSignIn() => _signIn?.Cancel();
}

public sealed partial class TenantSelectionViewModel(
    IAuthenticationService auth, ErpApiClient api, SessionState session, PageFactory pages, MyProfile profile) : ViewModelBase
{
    public string Greeting { get; } = $"Hola, {profile.DisplayName}";

    public ObservableCollection<Membership> Memberships { get; } = [.. profile.Memberships];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EnterCommand))]
    public partial Membership? Selected { get; set; } = profile.Memberships.Count == 1 ? profile.Memberships[0] : null;

    private bool CanEnter() => Selected is not null;

    /// <summary>La API valida membresía y permisos de la empresa elegida (403 si no corresponde); aquí solo se selecciona.</summary>
    [RelayCommand(CanExecute = nameof(CanEnter))]
    private Task EnterAsync() => RunAsync(async () =>
    {
        session.SelectTenant(Selected!.TenantId, Selected.TenantName);
        try
        {
            var current = await api.GetCurrentTenantAsync();
            session.SetTenantDetails(current.MyPermissions, current.EnabledFeatures);
            pages.Navigator.NavigateTo(pages.Shell(current));
        }
        catch (ApiException)
        {
            session.ClearTenant();
            throw;
        }
    });

    [RelayCommand]
    private async Task BackAsync()
    {
        session.SignOut();
        await auth.SignOutAsync(CancellationToken.None);
        pages.Navigator.NavigateTo(pages.Login());
    }
}

/// <summary>Panel inicial: datos legales (RUC, establecimientos, puntos de emisión) y sucursales de la empresa activa.</summary>
public sealed partial class DashboardViewModel : ViewModelBase
{
    private readonly ErpApiClient _api;
    private readonly PageFactory _pages;

    public DashboardViewModel(ErpApiClient api, SessionState session, PageFactory pages)
    {
        _api = api;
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
    public bool CanManageTaxpayer { get; }
    public bool CanReadAudit { get; }

    public ObservableCollection<Taxpayer> Taxpayers { get; } = [];
    public ObservableCollection<Establishment> Establishments { get; } = [];
    public ObservableCollection<EmissionPoint> EmissionPoints { get; } = [];

    public ObservableCollection<AuditEntry> AuditEntries { get; } = [];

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
    private Task LoadAuditAsync() => RunAsync(async () =>
    {
        Guid? actor = Guid.TryParse(AuditActorFilter, out var userId) ? userId : null;
        DateTimeOffset? from = DateTimeOffset.TryParse(AuditFromUtc, out var fromValue) ? fromValue : null;
        DateTimeOffset? to = DateTimeOffset.TryParse(AuditToUtc, out var toValue) ? toValue : null;
        var entries = await _api.GetAuditAsync(from, to, actor, AuditActionFilter);
        AuditEntries.Clear();
        foreach (var entry in entries) AuditEntries.Add(entry);
    });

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

    public BranchesViewModel(ErpApiClient api, SessionState session)
    {
        _api = api;
        CanManage = session.Can("platform.branches.manage");
        _ = LoadCommand.ExecuteAsync(null);
    }

    /// <summary>Solo UX: la API rechaza la creación si el usuario no tiene el permiso.</summary>
    public bool CanManage { get; }

    public ObservableCollection<Branch> Branches { get; } = [];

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
