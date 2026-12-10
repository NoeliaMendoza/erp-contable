using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ERP.Frontend.Shared.Mvvm;

/// <summary>
/// Paginación en cliente para listas que la API entrega completas (auditoría, sucursales, usuarios…).
/// Expone la página visible en <see cref="Items"/> y se enlaza directo a <c>PaginationBar</c>.
/// </summary>
public sealed partial class ClientPager<T> : ObservableObject
{
    private readonly int _pageSize;
    private List<T> _all = [];

    public ClientPager(int pageSize = 15) => _pageSize = Math.Max(1, pageSize);

    /// <summary>Sigue una colección observable: cada cambio en la fuente recalcula la página.</summary>
    public ClientPager(ObservableCollection<T> source, int pageSize = 15) : this(pageSize)
    {
        source.CollectionChanged += (_, e) =>
        {
            // Las altas sucesivas en una carga nueva vuelven a la primera página solo cuando la fuente se vacía.
            if (e.Action == NotifyCollectionChangedAction.Reset)
                Page = 1;
            SetSource(source);
        };
        SetSource(source);
    }

    public ObservableCollection<T> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious), nameof(CanGoNext))]
    public partial int Page { get; private set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious), nameof(CanGoNext))]
    public partial int TotalPages { get; private set; } = 1;

    [ObservableProperty]
    public partial int TotalCount { get; private set; }

    public bool CanGoPrevious => Page > 1;

    public bool CanGoNext => Page < TotalPages;

    public void SetSource(IEnumerable<T>? items)
    {
        _all = items?.ToList() ?? [];
        TotalCount = _all.Count;
        TotalPages = Math.Max(1, (int)Math.Ceiling(_all.Count / (double)_pageSize));
        Page = Math.Clamp(Page, 1, TotalPages);
        Refresh();
    }

    [RelayCommand]
    private void Previous()
    {
        if (!CanGoPrevious)
            return;
        Page--;
        Refresh();
    }

    [RelayCommand]
    private void Next()
    {
        if (!CanGoNext)
            return;
        Page++;
        Refresh();
    }

    private void Refresh()
    {
        Items.Clear();
        foreach (var item in _all.Skip((Page - 1) * _pageSize).Take(_pageSize))
            Items.Add(item);
    }
}
