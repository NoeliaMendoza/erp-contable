using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace ERP.Frontend.Modules.Inventory.Views;

/// <summary>Tipo de bloque de un mensaje del chat.</summary>
public enum ChatBlockKind
{
    Paragraph,
    Heading,
    Bullet,
}

/// <summary>Trozo de texto con o sin negrita.</summary>
public sealed record ChatSpan(string Text, bool Bold);

/// <summary>Bloque de un mensaje: párrafo, título o viñeta (con su marcador, por ejemplo «•» o «2.»).</summary>
public sealed record ChatBlock(ChatBlockKind Kind, IReadOnlyList<ChatSpan> Spans, string Marker = "");

/// <summary>
/// Convierte el texto que devuelve el modelo (Markdown sencillo: **negrita**, listas con guiones o números, títulos con #,
/// tablas con |) en bloques legibles, para que el usuario nunca vea los símbolos.
/// </summary>
public static partial class ChatMarkdown
{
    public static readonly AttachedProperty<string?> TextProperty =
        AvaloniaProperty.RegisterAttached<StackPanel, string?>("Text", typeof(ChatMarkdown));

    static ChatMarkdown() => TextProperty.Changed.AddClassHandler<StackPanel>((panel, _) => Render(panel));

    public static string? GetText(StackPanel element) => element.GetValue(TextProperty);

    public static void SetText(StackPanel element, string? value) => element.SetValue(TextProperty, value);

    public static IReadOnlyList<ChatBlock> Parse(string? text)
    {
        var blocks = new List<ChatBlock>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return blocks;
        }

        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || TableSeparator().IsMatch(line) || HorizontalRule().IsMatch(line))
            {
                continue;
            }

            if (line.StartsWith('|'))
            {
                var cells = line.Trim('|').Split('|').Select(c => c.Trim()).Where(c => c.Length > 0);
                blocks.Add(new ChatBlock(ChatBlockKind.Bullet, Spans(string.Join(", ", cells)), "•"));
                continue;
            }

            var heading = Heading().Match(line);
            if (heading.Success)
            {
                blocks.Add(new ChatBlock(ChatBlockKind.Heading, [new ChatSpan(Clean(heading.Groups[1].Value), true)]));
                continue;
            }

            var bullet = Bullet().Match(line);
            if (bullet.Success)
            {
                blocks.Add(new ChatBlock(ChatBlockKind.Bullet, Spans(bullet.Groups[1].Value), "•"));
                continue;
            }

            var numbered = Numbered().Match(line);
            if (numbered.Success)
            {
                blocks.Add(new ChatBlock(ChatBlockKind.Bullet, Spans(numbered.Groups[2].Value), numbered.Groups[1].Value + "."));
                continue;
            }

            // Una línea que es solo negrita funciona como título de sección.
            var wholeBold = WholeBold().Match(line);
            if (wholeBold.Success)
            {
                blocks.Add(new ChatBlock(ChatBlockKind.Heading, [new ChatSpan(Clean(wholeBold.Groups[1].Value), true)]));
                continue;
            }

            blocks.Add(new ChatBlock(ChatBlockKind.Paragraph, Spans(line)));
        }

        return blocks;
    }

    /// <summary>Separa la negrita (**texto**) del resto y quita los demás símbolos de formato.</summary>
    internal static IReadOnlyList<ChatSpan> Spans(string line)
    {
        var spans = new List<ChatSpan>();
        var parts = line.Split("**");
        for (var i = 0; i < parts.Length; i++)
        {
            var text = Clean(parts[i]);
            if (text.Length > 0)
            {
                spans.Add(new ChatSpan(text, i % 2 == 1));
            }
        }

        return spans;
    }

    private static string Clean(string value) => value.Replace("`", string.Empty, StringComparison.Ordinal)
        .Replace("__", string.Empty, StringComparison.Ordinal);

    private static void Render(StackPanel panel)
    {
        panel.Children.Clear();
        foreach (var block in Parse(GetText(panel)))
        {
            var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
            text.Classes.Add("message");
            foreach (var span in block.Spans)
            {
                text.Inlines!.Add(new Run(span.Text) { FontWeight = span.Bold ? FontWeight.SemiBold : FontWeight.Normal });
            }

            if (block.Kind == ChatBlockKind.Heading)
            {
                text.Classes.Add("heading");
                panel.Children.Add(text);
                continue;
            }

            if (block.Kind == ChatBlockKind.Paragraph)
            {
                panel.Children.Add(text);
                continue;
            }

            var marker = new TextBlock { Text = block.Marker, MinWidth = 16 };
            marker.Classes.Add("bullet-marker");
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            row.Classes.Add("bullet");
            Grid.SetColumn(text, 1);
            row.Children.Add(marker);
            row.Children.Add(text);
            panel.Children.Add(row);
        }
    }

    [GeneratedRegex(@"^#{1,6}\s*(.+)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^[-*•]\s+(.+)$")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"^(\d{1,2})[.)]\s+(.+)$")]
    private static partial Regex Numbered();

    [GeneratedRegex(@"^\*\*([^*]+?)\*\*:?$")]
    private static partial Regex WholeBold();

    [GeneratedRegex(@"^\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)*\|?$")]
    private static partial Regex TableSeparator();

    [GeneratedRegex(@"^([-*_])\1{2,}$")]
    private static partial Regex HorizontalRule();
}
