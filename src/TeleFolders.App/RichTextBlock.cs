using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using TeleFolders.Core;

namespace TeleFolders.Wpf;

/// <summary>TextBlock that draws bold/italic/code/spoiler/links from TDLib text entities.</summary>
public sealed class RichTextBlock : TextBlock
{
    public static readonly DependencyProperty RichProperty = DependencyProperty.Register(
        nameof(Rich), typeof(RichContent), typeof(RichTextBlock),
        new PropertyMetadata(null, (d, _) => ((RichTextBlock)d).Rebuild()));

    public RichContent? Rich
    {
        get => (RichContent?)GetValue(RichProperty);
        set => SetValue(RichProperty, value);
    }

    /// <summary>(entity type, value): url, textlink, email, phone, mention, mentionname, hashtag, command.</summary>
    public static event Action<string, string>? EntityClicked;

    private static readonly Brush LinkBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x6A, 0xB3, 0xF3)));
    private static readonly Brush CodeBackground = Freeze(new SolidColorBrush(Color.FromArgb(0x33, 0x00, 0x00, 0x00)));
    private static readonly Brush QuoteBackground = Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0x6A, 0xB3, 0xF3)));
    private static readonly Brush SpoilerBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x4A, 0x5C, 0x6E)));
    private static readonly FontFamily Mono = new("Consolas, Courier New");

    private static Brush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    private void Rebuild()
    {
        Inlines.Clear();
        var c = Rich;
        if (c is null || c.Text.Length == 0) return;

        var text = c.Text;
        var spans = new List<(int From, int To, TextEntity E)>();
        var cuts = new SortedSet<int> { 0, text.Length };
        foreach (var e in c.Entities)
        {
            var from = Math.Clamp(e.Offset, 0, text.Length);
            var to = Math.Clamp(e.Offset + e.Length, 0, text.Length);
            if (to <= from) continue;
            spans.Add((from, to, e));
            cuts.Add(from);
            cuts.Add(to);
        }

        var points = cuts.ToList();
        for (var i = 0; i < points.Count - 1; i++)
        {
            var from = points[i];
            var to = points[i + 1];
            var active = spans.Where(s => s.From <= from && s.To >= to).Select(s => s.E).ToList();
            Inlines.Add(Make(text.Substring(from, to - from), active));
        }
    }

    private static Inline Make(string segment, List<TextEntity> active)
    {
        var run = new Run(segment);
        TextDecorationCollection? decorations = null;
        string? linkType = null;
        var linkValue = segment;

        foreach (var e in active)
        {
            switch (e.Type)
            {
                case "bold": run.FontWeight = FontWeights.Bold; break;
                case "italic": run.FontStyle = FontStyles.Italic; break;
                case "underline":
                    decorations ??= new TextDecorationCollection();
                    decorations.Add(TextDecorations.Underline[0]);
                    break;
                case "strike":
                    decorations ??= new TextDecorationCollection();
                    decorations.Add(TextDecorations.Strikethrough[0]);
                    break;
                case "code":
                case "pre":
                    run.FontFamily = Mono;
                    run.Background = CodeBackground;
                    break;
                case "quote":
                    run.Background = QuoteBackground;
                    break;
                case "spoiler":
                    HideSpoiler(run);
                    break;
                case "textlink": linkType = "textlink"; linkValue = e.Value; break;
                case "mentionname": linkType = "mentionname"; linkValue = e.Value; break;
                case "url":
                case "email":
                case "phone":
                case "mention":
                case "hashtag":
                case "command":
                    linkType = e.Type;
                    break;
            }
        }
        if (decorations is not null) run.TextDecorations = decorations;
        if (linkType is null) return run;

        var link = new Hyperlink(run)
        {
            Foreground = LinkBrush,
            TextDecorations = null,
            Cursor = Cursors.Hand,
        };
        var type = linkType;
        var value = linkValue;
        link.Click += (_, _) => EntityClicked?.Invoke(type, value);
        return link;
    }

    private static void HideSpoiler(Run run)
    {
        run.Background = SpoilerBrush;
        run.Foreground = SpoilerBrush;
        run.Cursor = Cursors.Hand;
        run.MouseLeftButtonDown += (_, e) =>
        {
            run.Background = Brushes.Transparent;
            run.ClearValue(TextElement.ForegroundProperty);
            run.Cursor = Cursors.Arrow;
            e.Handled = true;
        };
    }
}
