using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Inventory.ViewModels;

/// <summary>
/// Chat con Orvi. La conversación vive solo en esta pantalla: se envía completa en cada pregunta y no se guarda en
/// el servidor. Las ofertas que Orvi propone se abren para revisión; nada se crea sin el clic del usuario.
/// </summary>
public sealed partial class OrviChatViewModel(LossPreventionApi api, bool canManage, Action<PromotionPreviewItem> openProposal)
    : ObservableObject
{
    private const int MaxLength = 2000;

    public ObservableCollection<ChatBubble> Messages { get; } =
    [
        ChatBubble.FromOrvi(
            "¡Hola! Soy Orvi. Reviso tus vencimientos, la mercadería quieta y las fechas de venta para que no pierdas plata. "
            + "Pregúntame lo que quieras o usa una de las sugerencias."),
    ];

    public IReadOnlyList<string> Suggestions { get; } =
    [
        "¿Qué me puede hacer perder plata este mes?",
        "¿Qué producto debo poner en oferta primero?",
        "¿Qué preparo para la próxima fecha comercial?",
    ];

    public bool CanManage { get; } = canManage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string Draft { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    [NotifyPropertyChangedFor(nameof(CanType), nameof(ShowSuggestions))]
    public partial bool IsThinking { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanType), nameof(ShowSuggestions))]
    public partial bool IsEnabled { get; private set; } = true;

    [ObservableProperty]
    public partial string? StatusMessage { get; private set; }

    public bool CanType => IsEnabled && !IsThinking;

    /// <summary>Las sugerencias ayudan a empezar; desaparecen cuando ya hay conversación.</summary>
    public bool ShowSuggestions => CanType && Messages.Count == 1;

    /// <summary>Si el servidor no tiene clave del servicio de IA, el chat lo explica en lugar de fallar en cada pregunta.</summary>
    internal async Task CheckStatusAsync()
    {
        try
        {
            var status = await api.AssistantStatusAsync();
            IsEnabled = status.Enabled;
            StatusMessage = status.Enabled ? null : status.Message;
        }
        catch (ApiException ex)
        {
            IsEnabled = false;
            StatusMessage = ex.Message;
        }
    }

    private bool CanSend() => CanType && !string.IsNullOrWhiteSpace(Draft);

    [RelayCommand(CanExecute = nameof(CanSend))]
    private Task SendAsync()
    {
        var text = Draft.Trim();
        Draft = string.Empty;
        return AskAsync(text);
    }

    [RelayCommand]
    private Task UseSuggestionAsync(string suggestion) => AskAsync(suggestion);

    [RelayCommand]
    private void Review(PromotionPreviewItem proposal) => openProposal(proposal);

    [RelayCommand]
    private void Clear()
    {
        while (Messages.Count > 1)
        {
            Messages.RemoveAt(Messages.Count - 1);
        }

        OnPropertyChanged(nameof(ShowSuggestions));
    }

    internal async Task AskAsync(string question)
    {
        if (!CanType || string.IsNullOrWhiteSpace(question))
        {
            return;
        }

        if (question.Length > MaxLength)
        {
            question = question[..MaxLength];
        }

        Messages.Add(ChatBubble.FromUser(question));
        var thinking = ChatBubble.Thinking();
        Messages.Add(thinking);
        IsThinking = true;
        try
        {
            var history = Messages
                .Where(m => !m.IsPending && !m.IsError && m != Messages[0])
                .Select(m => new ChatTurnDto(m.IsUser ? "user" : "assistant", m.Text))
                .ToList();
            var response = await api.ChatAsync(new ChatRequestDto(history));
            Messages.Remove(thinking);
            Messages.Add(ChatBubble.FromOrvi(
                string.IsNullOrWhiteSpace(response.Reply) ? "Listo." : response.Reply,
                CanManage ? response.Proposals : []));
        }
        catch (ApiException ex)
        {
            Messages.Remove(thinking);
            Messages.Add(ChatBubble.Failure(ex.Message));
        }
        catch (TaskCanceledException)
        {
            Messages.Remove(thinking);
            Messages.Add(ChatBubble.Failure("Orvi tardó demasiado en responder. Intente con una pregunta más concreta."));
        }
        finally
        {
            IsThinking = false;
            OnPropertyChanged(nameof(ShowSuggestions));
        }
    }
}

public sealed record ChatBubble(string Text, bool IsUser, bool IsPending, bool IsError, IReadOnlyList<PromotionPreviewItem> Proposals)
{
    public bool IsOrvi => !IsUser;

    public bool HasProposals => Proposals.Count > 0;

    public static ChatBubble FromUser(string text) => new(text, true, false, false, []);

    public static ChatBubble FromOrvi(string text, IReadOnlyList<PromotionPreviewItem>? proposals = null) =>
        new(text, false, false, false, proposals ?? []);

    public static ChatBubble Thinking() => new("Orvi está revisando tus datos…", false, true, false, []);

    public static ChatBubble Failure(string text) => new(text, false, false, true, []);
}
