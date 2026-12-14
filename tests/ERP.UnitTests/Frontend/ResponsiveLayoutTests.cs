using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ERP.Frontend.Shared.Controls;

namespace ERP.UnitTests.Frontend;

/// <summary>
/// Acomodo en ventanas angostas (1366 × 768 con escalado al 125 %): el formulario lateral pasa debajo del listado
/// y las tablas anchas se desplazan en horizontal en lugar de aplastar columnas.
/// </summary>
public sealed class ResponsiveLayoutTests
{
    private static (Grid Split, Border Form, Grid Head) SideForm()
    {
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("130,*,110,110,200") };
        head.Children.Add(new TextBlock { Text = "Nombre", [Grid.ColumnProperty] = 1 });
        var list = new StackPanel { Children = { new Border { Classes = { "table-head" }, Child = head } } };
        var form = new Border { Width = 340, Height = 200, [Grid.ColumnProperty] = 1, VerticalAlignment = VerticalAlignment.Top };
        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 24, Children = { list, form } };
        ResponsiveSplit.SetIsEnabled(split, true);
        return (split, form, head);
    }

    [Fact]
    public async Task Apila_el_formulario_cuando_la_columna_flexible_se_aplasta_y_lo_regresa_al_ensanchar()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (split, form, head) = SideForm();
            var window = HeadlessUi.Show(split, 1300, 700);
            await HeadlessUi.SettleAsync(200);
            Assert.False(ResponsiveSplit.GetIsStacked(split));
            Assert.True(head.ColumnDefinitions[1].ActualWidth > 100);

            window.Width = 840;
            await HeadlessUi.WaitUntilAsync(() => ResponsiveSplit.GetIsStacked(split));
            await HeadlessUi.SettleAsync(100);
            Assert.Equal(1, Grid.GetRow(form));
            Assert.Equal(0, Grid.GetColumn(form));
            Assert.True(double.IsNaN(form.Width));
            Assert.True(head.ColumnDefinitions[1].ActualWidth > 100);

            window.Width = 1300;
            await HeadlessUi.WaitUntilAsync(() => !ResponsiveSplit.GetIsStacked(split));
            Assert.Equal(1, Grid.GetColumn(form));
            Assert.Equal(340, form.Width);
            window.Close();
        });
    }

    [Fact]
    public async Task Si_la_pantalla_abre_angosta_se_ensancha_y_vuelve_a_angostarse_queda_apilada_bien()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (split, form, _) = SideForm();
            var window = HeadlessUi.Show(split, 840, 700);
            await HeadlessUi.SettleAsync(300);
            Assert.True(ResponsiveSplit.GetIsStacked(split), $"no apiló al abrir: ancho {split.Bounds.Width}");
            window.Width = 1300;
            await HeadlessUi.SettleAsync(300);
            Assert.False(ResponsiveSplit.GetIsStacked(split), $"no volvió: ancho {split.Bounds.Width}");
            await HeadlessUi.SettleAsync(100);
            window.Width = 840;
            await HeadlessUi.WaitUntilAsync(() => ResponsiveSplit.GetIsStacked(split));
            await HeadlessUi.SettleAsync(100);

            Assert.Equal(1, Grid.GetRow(form));
            Assert.True(double.IsNaN(form.Width), $"ancho {form.Width}");
            Assert.True(form.Bounds.Y > 0, $"y {form.Bounds.Y}");
            window.Close();
        });
    }

    private sealed partial class FormModel : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
    {
        private string _formTitle = "Nueva bodega";

        public string FormTitle
        {
            get => _formTitle;
            set => SetProperty(ref _formTitle, value);
        }
    }

    [Fact]
    public async Task Al_editar_con_la_pantalla_apilada_baja_hasta_el_formulario()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (split, form, _) = SideForm();
            var model = new FormModel();
            split.DataContext = model;
            ((StackPanel)split.Children[0]).Children.Add(new Border { Height = 1500 });
            var page = new ScrollViewer { Content = split };
            var window = HeadlessUi.Show(page, 840, 500);
            await HeadlessUi.WaitUntilAsync(() => ResponsiveSplit.GetIsStacked(split));
            Assert.Equal(0, page.Offset.Y);

            model.FormTitle = "Editar NORTE";
            await HeadlessUi.WaitUntilAsync(() => page.Offset.Y > 1000);
            window.Close();
        });
    }

    [Fact]
    public async Task Con_ancho_minimo_explicito_apila_solo_por_debajo_de_ese_ancho()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var fields = new Border { Height = 40 };
            var buttons = new Border { Width = 400, Height = 40, [Grid.ColumnProperty] = 1 };
            var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { fields, buttons } };
            ResponsiveSplit.SetMinPrimaryWidth(split, 520);
            var window = HeadlessUi.Show(split, 1000, 300);
            await HeadlessUi.SettleAsync(200);
            Assert.False(ResponsiveSplit.GetIsStacked(split));

            window.Width = 880;
            await HeadlessUi.WaitUntilAsync(() => ResponsiveSplit.GetIsStacked(split));
            Assert.Equal(1, Grid.GetRow(buttons));
            window.Close();
        });
    }

    [Fact]
    public async Task La_tabla_ancha_llena_la_vista_y_se_desplaza_solo_si_no_cabe()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*,300"), Height = 40 };
            var viewport = new TableViewport { MinContentWidth = 1000, Child = row };
            var scroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = viewport,
            };
            var window = HeadlessUi.Show(scroller, 1200, 300);
            await HeadlessUi.SettleAsync(200);
            Assert.Equal(1200, row.Bounds.Width, 0);
            Assert.Equal(scroller.Viewport.Width, scroller.Extent.Width, 0);

            window.Width = 800;
            await HeadlessUi.SettleAsync(200);
            Assert.Equal(1000, row.Bounds.Width, 0);
            Assert.True(scroller.Extent.Width > scroller.Viewport.Width);
            window.Close();
        });
    }

    [Fact]
    public async Task La_rueda_sobre_una_tabla_ancha_sigue_bajando_la_pagina()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var table = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = new TableViewport { MinContentWidth = 1000, Child = new Border { Height = 300, Background = Brushes.White } },
            };
            var page = new ScrollViewer
            {
                Content = new StackPanel { Children = { table, new Border { Height = 2000 } } },
            };
            var window = HeadlessUi.Show(page, 800, 400);
            await HeadlessUi.SettleAsync(200);

            window.MouseWheel(new Point(200, 100), new Vector(0, -3), RawInputModifiers.None);
            await HeadlessUi.SettleAsync(100);

            Assert.True(page.Offset.Y > 0, $"La página no bajó: {page.Offset.Y}");
            window.Close();
        });
    }
}
