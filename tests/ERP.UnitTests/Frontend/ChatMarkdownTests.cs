using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using ERP.Frontend.Modules.Inventory.Views;

namespace ERP.UnitTests.Frontend;

/// <summary>Las respuestas de Orvi se muestran con formato y sin los símbolos de Markdown que devuelve el modelo.</summary>
public sealed class ChatMarkdownTests
{
    [Fact]
    public void Convierte_negritas_listas_titulos_y_tablas_en_bloques_sin_simbolos()
    {
        var blocks = ChatMarkdown.Parse("""
            ### Resumen
            Tienes **USD 220,87** en riesgo.

            **Acciones recomendadas**
            - **Semilla de maíz** (8 uds). Oferta 15 %.
            * Bomba de mochila
            2) Revisa `la vacuna`
            | Producto | Lote |
            |---|---|
            | Vacuna | VR-2601 |
            ---
            """);

        Assert.Collection(blocks,
            b => Assert.Equal((ChatBlockKind.Heading, "Resumen"), (b.Kind, b.Spans[0].Text)),
            b =>
            {
                Assert.Equal(ChatBlockKind.Paragraph, b.Kind);
                Assert.Equal(["Tienes ", "USD 220,87", " en riesgo."], b.Spans.Select(s => s.Text));
                Assert.Equal([false, true, false], b.Spans.Select(s => s.Bold));
            },
            b => Assert.Equal((ChatBlockKind.Heading, "Acciones recomendadas"), (b.Kind, b.Spans[0].Text)),
            b =>
            {
                Assert.Equal((ChatBlockKind.Bullet, "•"), (b.Kind, b.Marker));
                Assert.Equal(new ChatSpan("Semilla de maíz", true), b.Spans[0]);
            },
            b => Assert.Equal("Bomba de mochila", Assert.Single(b.Spans).Text),
            b => Assert.Equal(("2.", "Revisa la vacuna"), (b.Marker, Assert.Single(b.Spans).Text)),
            b => Assert.Equal("Producto, Lote", Assert.Single(b.Spans).Text),
            b => Assert.Equal("Vacuna, VR-2601", Assert.Single(b.Spans).Text));
        Assert.Empty(ChatMarkdown.Parse("  "));
        Assert.Empty(ChatMarkdown.Parse(null));
    }

    [Fact]
    public Task El_chat_dibuja_el_mensaje_con_negrita_y_vinetas() => HeadlessUi.RunAsync(() =>
    {
        var panel = new StackPanel();
        ChatMarkdown.SetText(panel, "Hola **Noelia**\n- Vacuna\n### Fechas");

        Assert.Equal("Hola **Noelia**\n- Vacuna\n### Fechas", ChatMarkdown.GetText(panel));
        Assert.Equal(3, panel.Children.Count);
        var paragraph = Assert.IsType<SelectableTextBlock>(panel.Children[0]);
        var bold = Assert.IsType<Run>(paragraph.Inlines![1]);
        Assert.Equal(("Noelia", FontWeight.SemiBold), (bold.Text, bold.FontWeight));
        var bullet = Assert.IsType<Grid>(panel.Children[1]);
        Assert.Equal("•", Assert.IsType<TextBlock>(bullet.Children[0]).Text);
        Assert.Contains("heading", Assert.IsType<SelectableTextBlock>(panel.Children[2]).Classes);

        ChatMarkdown.SetText(panel, null);
        Assert.Empty(panel.Children);
        return Task.CompletedTask;
    });
}
