using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Inventory.ViewModels;

/// <summary>
/// Asistente anti-pérdidas: qué lotes no alcanzarán a venderse antes de vencer, qué mercadería está quieta, qué
/// fechas comerciales vienen, y Orvi para conversarlo. Toda oferta se crea solo cuando el usuario la confirma.
/// </summary>
public sealed partial class LossPreventionViewModel : ViewModelBase
{
    private readonly LossPreventionApi _api;

    public LossPreventionViewModel(LossPreventionApi api, SessionState session, InventoryLiveRefresh? live = null)
    {
        _api = api;
        Live = live ?? new();
        CanManage = session.Can("inventory.promotions.manage");
        CanChat = session.Can("assistant.use");
        Chat = new OrviChatViewModel(api, CanManage, OpenProposal);
        _ = LoadCommand.ExecuteAsync(null);
        if (CanChat)
        {
            _ = Chat.CheckStatusAsync();
        }
    }

    public InventoryLiveRefresh Live { get; }

    /// <summary>Solo UX: la API rechaza crear o terminar ofertas sin permiso.</summary>
    public bool CanManage { get; }

    public bool CanChat { get; }

    public OrviChatViewModel Chat { get; }

    public ObservableCollection<ExpiringLotRow> ExpiringLots { get; } = [];

    public ObservableCollection<IdleStockRow> IdleStock { get; } = [];

    public ObservableCollection<CommercialDateRow> CommercialDates { get; } = [];

    public ObservableCollection<PromotionRow> Promotions { get; } = [];

    public ClientPager<ExpiringLotRow> ExpiringPage => _expiringPage ??= new(ExpiringLots, 8);
    private ClientPager<ExpiringLotRow>? _expiringPage;

    public ClientPager<IdleStockRow> IdlePage => _idlePage ??= new(IdleStock, 6);
    private ClientPager<IdleStockRow>? _idlePage;

    public ClientPager<PromotionRow> PromotionsPage => _promotionsPage ??= new(Promotions, 6);
    private ClientPager<PromotionRow>? _promotionsPage;

    [ObservableProperty]
    public partial LossSummary? Summary { get; private set; }

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    // ── Oferta en preparación (desde una fila o desde una propuesta de Orvi) ──

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOfferOpen))]
    public partial OfferDraft? Draft { get; private set; }

    [ObservableProperty]
    public partial PromotionPreviewItem? DraftPreview { get; private set; }

    [ObservableProperty]
    public partial string DraftDiscount { get; set; } = string.Empty;

    [ObservableProperty]
    public partial DateTime? DraftValidTo { get; set; }

    [ObservableProperty]
    public partial string? DraftError { get; private set; }

    [ObservableProperty]
    public partial PromotionRow? PendingCancel { get; private set; }

    public bool IsOfferOpen => Draft is not null;

    public string ValueAtRiskLabel => Money.Usd(Summary?.ValueAtRisk ?? 0);

    public string RecoverableLabel => Money.Usd(Summary?.RecoverableAmount ?? 0);

    public string IdleValueLabel => Money.Usd(Summary?.IdleValue ?? 0);

    public string ExpiredValueLabel => Money.Usd(Summary?.ExpiredValue ?? 0);

    public string LotsAtRiskLabel => $"{Summary?.LotsAtRisk ?? 0} lote(s) en riesgo";

    public string PromotionsLabel => $"{Summary?.ActivePromotions ?? 0} oferta(s) activa(s)";

    public bool NoExpiring => !IsBusy && ExpiringLots.Count == 0;

    public bool NoIdle => !IsBusy && IdleStock.Count == 0;

    public bool NoPromotions => !IsBusy && Promotions.Count == 0;

    public bool NoCommercialDates => !IsBusy && CommercialDates.Count == 0;

    // ───── Secciones (una a la vez, para no obligar a recorrer toda la página) ─────

    public const string ExpiringSection = "expiring";
    public const string IdleSection = "idle";
    public const string DatesSection = "dates";
    public const string PromotionsSection = "promotions";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExpiringSection), nameof(IsIdleSection), nameof(IsDatesSection), nameof(IsPromotionsSection))]
    public partial string Section { get; set; } = ExpiringSection;

    public bool IsExpiringSection => Section == ExpiringSection;

    public bool IsIdleSection => Section == IdleSection;

    public bool IsDatesSection => Section == DatesSection;

    public bool IsPromotionsSection => Section == PromotionsSection;

    public string ExpiringTabLabel => $"Por vencer ({ExpiringLots.Count})";

    public string IdleTabLabel => $"Mercadería quieta ({IdleStock.Count})";

    public string DatesTabLabel => $"Fechas comerciales ({CommercialDates.Count})";

    public string PromotionsTabLabel => $"Ofertas activas ({Promotions.Count})";

    [RelayCommand]
    private void ShowSection(string section) => Section = section;

    /// <summary>Orvi se abre como panel lateral a pedido; cerrado, las tablas ocupan todo el ancho.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowChat), nameof(ShowChatLauncher))]
    public partial bool IsChatOpen { get; set; }

    public bool ShowChat => CanChat && IsChatOpen;

    public bool ShowChatLauncher => CanChat && !IsChatOpen;

    [RelayCommand]
    private void ToggleChat() => IsChatOpen = !IsChatOpen;

    [RelayCommand]
    private Task LoadAsync() => RunAsync(() => RefreshLiveAsync(CancellationToken.None));

    internal async Task RefreshLiveAsync(CancellationToken ct)
    {
        var reportTask = _api.GetReportAsync(ct);
        var promotionsTask = _api.ListPromotionsAsync(ct);
        var report = await reportTask;
        var promotions = await promotionsTask;
        ct.ThrowIfCancellationRequested();

        Summary = report.Summary;
        Replace(ExpiringLots, report.ExpiringLots);
        Replace(IdleStock, report.IdleStock);
        Replace(CommercialDates, report.CommercialDates);
        Replace(Promotions, promotions);
        OnPropertyChanged(nameof(ValueAtRiskLabel));
        OnPropertyChanged(nameof(RecoverableLabel));
        OnPropertyChanged(nameof(IdleValueLabel));
        OnPropertyChanged(nameof(ExpiredValueLabel));
        OnPropertyChanged(nameof(LotsAtRiskLabel));
        OnPropertyChanged(nameof(PromotionsLabel));
        OnPropertyChanged(nameof(NoExpiring));
        OnPropertyChanged(nameof(NoIdle));
        OnPropertyChanged(nameof(NoPromotions));
        OnPropertyChanged(nameof(NoCommercialDates));
        OnPropertyChanged(nameof(ExpiringTabLabel));
        OnPropertyChanged(nameof(IdleTabLabel));
        OnPropertyChanged(nameof(DatesTabLabel));
        OnPropertyChanged(nameof(PromotionsTabLabel));
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> rows)
    {
        target.Clear();
        foreach (var row in rows)
        {
            target.Add(row);
        }
    }

    [RelayCommand]
    private Task OfferForLotAsync(ExpiringLotRow lot)
    {
        var days = Math.Clamp(lot.DaysToExpire - 1, 1, 60);
        return OpenDraftAsync(new OfferDraft(lot.ProductId, $"{lot.Sku} {lot.ProductName}", lot.LotId,
            $"Lote {lot.LotCode} vence el {Money.Date(lot.ExpirationDate)}: {Money.Qty(lot.QuantityAtRisk)} unidad(es) no alcanzan a venderse."),
            lot.RecommendedDiscountPercent ?? 10, days);
    }

    [RelayCommand]
    private Task OfferForIdleAsync(IdleStockRow item) =>
        OpenDraftAsync(new OfferDraft(item.ProductId, $"{item.Sku} {item.ProductName}", null,
                item.LastSaleDate is { } last
                    ? $"Última venta el {Money.Date(last)}. Hay {item.ValueLabel} en mercadería detenida."
                    : $"Nunca se ha vendido. Hay {item.ValueLabel} en mercadería detenida."),
            item.RecommendedDiscountPercent ?? 15, 21);

    /// <summary>Una propuesta de Orvi llega con todos los datos: se abre ya revisada, lista para confirmar.</summary>
    internal void OpenProposal(PromotionPreviewItem proposal)
    {
        // La oferta se revisa en la página: el panel de Orvi se cierra para dejarla a la vista.
        IsChatOpen = false;
        Draft = new OfferDraft(proposal.ProductId, $"{proposal.Sku} {proposal.ProductName}", proposal.LotId, proposal.Reason)
        {
            ValidFrom = proposal.ValidFrom,
        };
        DraftDiscount = proposal.DiscountPercent.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
        DraftValidTo = proposal.ValidTo.ToDateTime(TimeOnly.MinValue);
        DraftPreview = proposal;
        DraftError = null;
        SuccessMessage = null;
    }

    private async Task OpenDraftAsync(OfferDraft draft, decimal discount, int days)
    {
        Draft = draft;
        DraftDiscount = discount.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
        DraftValidTo = DateTime.Today.AddDays(days);
        SuccessMessage = null;
        await PreviewDraftAsync();
    }

    partial void OnDraftDiscountChanged(string value) => DraftPreview = null;

    partial void OnDraftValidToChanged(DateTime? value) => DraftPreview = null;

    [RelayCommand]
    private async Task PreviewDraftAsync()
    {
        if (BuildRequest() is not { } request)
        {
            return;
        }

        try
        {
            var preview = await _api.PreviewAsync(request);
            DraftPreview = preview.IsValid ? preview : null;
            DraftError = preview.IsValid ? null : preview.Problem;
        }
        catch (ApiException ex)
        {
            DraftError = ex.Message;
        }
    }

    [RelayCommand]
    private async Task ConfirmOfferAsync()
    {
        if (IsBusy || BuildRequest() is not { } request)
        {
            return;
        }

        await RunAsync(async () =>
        {
            try
            {
                var created = await _api.CreateAsync(request);
                Draft = null;
                DraftPreview = null;
                SuccessMessage = $"Oferta creada: {created.ProductName} a {Money.Usd(created.UnitPrice)} hasta el {Money.Date(created.ValidTo)}. Se aplica sola al vender.";
            }
            catch (ApiException ex)
            {
                DraftError = ex.Message;
            }
        });

        if (Draft is null)
        {
            await LoadAsync();
        }
    }

    [RelayCommand]
    private void CloseOffer()
    {
        Draft = null;
        DraftPreview = null;
        DraftError = null;
    }

    private CreatePromotion? BuildRequest()
    {
        DraftError = null;
        if (Draft is not { } draft)
        {
            return null;
        }

        if (!decimal.TryParse(DraftDiscount, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.CurrentCulture, out var discount)
            || discount is < 1 or > 90)
        {
            DraftError = "El descuento debe estar entre 1 y 90 %.";
            return null;
        }

        if (DraftValidTo is not { } validTo)
        {
            DraftError = "Elija hasta qué fecha dura la oferta.";
            return null;
        }

        return new CreatePromotion(draft.ProductId, discount, DateOnly.FromDateTime(validTo.Date), draft.ValidFrom, null, draft.Reason, draft.LotId);
    }

    [RelayCommand]
    private void AskCancel(PromotionRow promotion) => PendingCancel = promotion;

    [RelayCommand]
    private void KeepPromotion() => PendingCancel = null;

    [RelayCommand]
    private async Task ConfirmCancelAsync()
    {
        if (IsBusy || PendingCancel is not { } promotion)
        {
            return;
        }

        PendingCancel = null;
        await RunAsync(async () =>
        {
            await _api.CancelAsync(promotion.Id);
            SuccessMessage = $"Oferta de {promotion.ProductName} terminada. El producto vuelve a su precio normal.";
        });
        await LoadAsync();
    }

    [RelayCommand]
    private void AskOrvi(string question) => _ = Chat.AskAsync(question);
}

/// <summary>Oferta que el usuario está revisando antes de confirmarla.</summary>
public sealed record OfferDraft(Guid ProductId, string ProductLabel, Guid? LotId, string Reason)
{
    public DateOnly? ValidFrom { get; init; }
}
