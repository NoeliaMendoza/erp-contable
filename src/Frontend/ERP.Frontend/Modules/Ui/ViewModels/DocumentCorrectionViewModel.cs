using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Ui.ViewModels;

public sealed record DocumentCorrectionLot(string LotCode, decimal Quantity);

public sealed record DocumentCorrectionLine(Guid LineId, decimal Quantity,
    IReadOnlyList<DocumentCorrectionLot>? Lots = null, IReadOnlyList<string>? SerialNumbers = null);

public sealed record DocumentCorrectionRequest(Guid CorrectionId, DateOnly Date, string Reason, string? SupplierReference,
    bool IsFull, IReadOnlyList<DocumentCorrectionLine> Lines);

public sealed record DocumentCorrectionResult(Guid? StockMovementId, Guid? JournalEntryId, decimal StockCost,
    string? NoteReference = null, decimal? NoteTotal = null);

public sealed partial class CorrectionLineInput(Guid id, string name, decimal originalQuantity,
    string trackingMode = "None") : ObservableObject
{
    public Guid Id { get; } = id;
    public string Name { get; } = name;
    public decimal OriginalQuantity { get; } = originalQuantity;
    public bool TracksLots => trackingMode == "Lot";
    public bool TracksSerials => trackingMode == "Serial";

    [ObservableProperty] public partial string? Quantity { get; set; }
    [ObservableProperty] public partial string? LotCode { get; set; }
    [ObservableProperty] public partial string? SerialNumbersText { get; set; }
}

public sealed partial class DocumentCorrectionViewModel(bool needsSupplierReference,
    Func<Guid, DocumentCorrectionRequest, Task<DocumentCorrectionResult>> submit) : ViewModelBase
{
    private Guid _documentId;
    private Guid _correctionId;
    private DocumentCorrectionRequest? _pending;
    public bool NeedsSupplierReference { get; } = needsSupplierReference;

    [ObservableProperty] public partial string? DocumentNumber { get; set; }
    [ObservableProperty] public partial DateTime? Date { get; set; }
    [ObservableProperty] public partial string? Reason { get; set; }
    [ObservableProperty] public partial string? SupplierReference { get; set; }
    [ObservableProperty] public partial bool IsFull { get; set; }
    [ObservableProperty] public partial bool RefundConfirmed { get; set; }
    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial bool AwaitingResult { get; set; }
    [ObservableProperty] public partial string? ResultMessage { get; set; }

    /// <summary>Solo ocupa espacio cuando hay formulario abierto o algún mensaje.</summary>
    public bool HasContent => IsOpen || IsBusy || ErrorMessage is not null || ResultMessage is not null;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsOpen) or nameof(IsBusy) or nameof(ErrorMessage) or nameof(ResultMessage))
            OnPropertyChanged(nameof(HasContent));
    }
    [ObservableProperty] public partial IReadOnlyList<CorrectionLineInput> Lines { get; set; } = [];

    public void Open(Guid id, string number, DateOnly documentDate, IReadOnlyList<CorrectionLineInput> lines)
    {
        if (IsBusy || AwaitingResult)
        {
            return;
        }

        _documentId = id;
        _correctionId = Guid.CreateVersion7();
        DocumentNumber = number;
        Date = documentDate.ToDateTime(TimeOnly.MinValue);
        Reason = null;
        SupplierReference = null;
        IsFull = false;
        RefundConfirmed = false;
        Lines = lines;
        ResultMessage = null;
        ErrorMessage = null;
        IsOpen = true;
    }

    [RelayCommand]
    private void Close()
    {
        if (!IsBusy && !AwaitingResult)
        {
            IsOpen = false;
            ErrorMessage = null;
        }
    }

    [RelayCommand]
    private Task SaveAsync()
    {
        if (IsBusy || !IsOpen || (_pending ?? ReadForm()) is not { } request)
        {
            return Task.CompletedTask;
        }

        _pending = request;
        AwaitingResult = true;
        return RunAsync(async () =>
        {
            try
            {
                var result = await submit(_documentId, request);
                _pending = null;
                AwaitingResult = false;
                IsOpen = false;
                var journal = result.JournalEntryId is { } journalId ? $"Asiento {journalId:D}." : "Sin asiento por importe cero.";
                var note = result.NoteReference is { } reference ? $" Nota de crédito simulada {reference} por USD {result.NoteTotal:N2}." : string.Empty;
                ResultMessage = $"Corrección registrada. Costo de inventario: USD {result.StockCost:N2}. {journal}{note}";
            }
            catch (ApiException ex) when ((int)ex.Status is >= 400 and < 500 and not 408)
            {
                _pending = null;
                AwaitingResult = false;
                throw;
            }
        });
    }

    private DocumentCorrectionRequest? ReadForm()
    {
        var reason = Reason?.Trim();
        if (Date is not { } date || string.IsNullOrWhiteSpace(reason) || !RefundConfirmed
            || (NeedsSupplierReference && string.IsNullOrWhiteSpace(SupplierReference)))
        {
            ErrorMessage = "Complete la fecha y el motivo, confirme el reintegro e ingrese la referencia del proveedor si corresponde.";
            return null;
        }

        var quantities = new List<DocumentCorrectionLine>();
        if (!IsFull)
        {
            foreach (var line in Lines.Where(l => !string.IsNullOrWhiteSpace(l.Quantity)))
            {
                if (!decimal.TryParse(line.Quantity!.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var quantity) || quantity <= 0m || quantity > line.OriginalQuantity
                    || decimal.Round(quantity, 4) != quantity)
                {
                    ErrorMessage = $"Revise la cantidad de {line.Name}. Debe ser positiva y no superar la cantidad original.";
                    return null;
                }

                var lots = line.TracksLots && !string.IsNullOrWhiteSpace(line.LotCode)
                    ? new[] { new DocumentCorrectionLot(line.LotCode.Trim(), quantity) }
                    : null;
                var serials = line.TracksSerials
                    ? line.SerialNumbersText?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    : null;
                if (serials is { Length: > 0 } && serials.Length != quantity)
                {
                    ErrorMessage = $"Ingrese un número de serie por cada unidad de {line.Name}.";
                    return null;
                }

                quantities.Add(new DocumentCorrectionLine(line.Id, quantity, lots, serials));
            }

            if (quantities.Count == 0)
            {
                ErrorMessage = "Ingrese la cantidad que desea devolver en al menos una línea.";
                return null;
            }
        }

        return new DocumentCorrectionRequest(_correctionId, DateOnly.FromDateTime(date), reason, SupplierReference?.Trim(), IsFull, quantities);
    }
}
