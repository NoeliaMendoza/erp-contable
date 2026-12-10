using System.Collections.ObjectModel;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.UnitTests.Frontend;

public sealed class ClientPagerTests
{
    [Fact]
    public void Pagina_la_fuente_y_se_mueve_entre_paginas()
    {
        var source = new ObservableCollection<int>(Enumerable.Range(1, 23));
        var pager = new ClientPager<int>(source, pageSize: 10);

        Assert.Equal(3, pager.TotalPages);
        Assert.Equal(23, pager.TotalCount);
        Assert.Equal(Enumerable.Range(1, 10), pager.Items);
        Assert.False(pager.CanGoPrevious);

        pager.NextCommand.Execute(null);
        pager.NextCommand.Execute(null);
        Assert.Equal(3, pager.Page);
        Assert.Equal([21, 22, 23], pager.Items);
        Assert.False(pager.CanGoNext);
    }

    [Fact]
    public void Al_recargar_la_fuente_vuelve_a_la_primera_pagina()
    {
        var source = new ObservableCollection<int>(Enumerable.Range(1, 30));
        var pager = new ClientPager<int>(source, pageSize: 10);
        pager.NextCommand.Execute(null);

        source.Clear();
        foreach (var value in Enumerable.Range(100, 5))
            source.Add(value);

        Assert.Equal(1, pager.Page);
        Assert.Equal(1, pager.TotalPages);
        Assert.Equal(Enumerable.Range(100, 5), pager.Items);
    }

    [Fact]
    public void Sin_fuente_queda_vacio_en_una_pagina()
    {
        var pager = new ClientPager<string>(pageSize: 10);
        pager.SetSource(null);

        Assert.Empty(pager.Items);
        Assert.Equal(1, pager.TotalPages);
    }
}
