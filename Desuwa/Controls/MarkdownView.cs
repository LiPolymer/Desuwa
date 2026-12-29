using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Desuwa.Controls;

/// <summary>
/// Lightweight, zero-dependency Fluent 2 Markdown renderer built on native Avalonia 12 controls.
/// Supports headings, paragraphs, nested bold/italic/inline-code/links, bullet &amp; numbered lists,
/// fenced code blocks, blockquotes, horizontal rules, and safe local relative images.
/// </summary>
public sealed partial class MarkdownView : UserControl {
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown));

    public static readonly StyledProperty<string?> BaseDirectoryProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(BaseDirectory));

    static readonly FontFamily MonoFont = new("Cascadia Code, Consolas, monospace");
    static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    readonly StackPanel _root = new() { Spacing = 8 };

    public MarkdownView() => Content = _root;

    public string? Markdown {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public string? BaseDirectory {
        get => GetValue(BaseDirectoryProperty);
        set => SetValue(BaseDirectoryProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty || change.Property == BaseDirectoryProperty)
            Rebuild();
    }

    void Rebuild() {
        _root.Children.Clear();
        var text = Markdown;
        if (string.IsNullOrWhiteSpace(text))
            return;

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int i = 0;
        while (i < lines.Length) {
            var line = lines[i];
            var trimmed = line.Trim();

            if (string.IsNullOrEmpty(trimmed)) {
                i++;
                continue;
            }

            // Fenced code block ```
            if (trimmed.StartsWith("```", StringComparison.Ordinal)) {
                var codeLines = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal)) {
                    codeLines.Add(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++; // consume closing ```
                _root.Children.Add(BuildCodeBlock(string.Join(Environment.NewLine, codeLines)));
                continue;
            }

            // Horizontal rule --- / *** / ___
            if (HorizontalRuleRegex().IsMatch(trimmed)) {
                _root.Children.Add(new Border {
                    Height = 1,
                    Margin = new Thickness(0, 6),
                    [!Border.BackgroundProperty] = this.GetResourceObservable("DividerStrokeColorDefaultBrush").ToBinding()
                });
                i++;
                continue;
            }

            // ATX Heading # .. ####
            var headingMatch = HeadingRegex().Match(trimmed);
            if (headingMatch.Success) {
                int level = headingMatch.Groups[1].Length;
                var content = headingMatch.Groups[2].Value.Trim();
                _root.Children.Add(BuildHeading(level, content));
                i++;
                continue;
            }

            // Standalone image ![alt](src)
            var imgMatch = StandaloneImageRegex().Match(trimmed);
            if (imgMatch.Success) {
                if (TryBuildImage(imgMatch.Groups[1].Value, imgMatch.Groups[2].Value) is { } imgControl)
                    _root.Children.Add(imgControl);
                i++;
                continue;
            }

            // Blockquote >
            if (trimmed.StartsWith('>')) {
                var quoteLines = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>')) {
                    var q = lines[i].TrimStart();
                    quoteLines.Add(q.Length > 1 && q[1] == ' ' ? q[2..] : q[1..]);
                    i++;
                }
                _root.Children.Add(BuildBlockquote(string.Join(" ", quoteLines)));
                continue;
            }

            // Unordered list - / * / +
            if (UnorderedListRegex().IsMatch(line)) {
                var listPanel = new StackPanel { Spacing = 5, Margin = new Thickness(4, 0, 0, 0) };
                while (i < lines.Length) {
                    var m = UnorderedListRegex().Match(lines[i]);
                    if (!m.Success) break;
                    listPanel.Children.Add(BuildListItem("•", m.Groups[1].Value.Trim()));
                    i++;
                }
                _root.Children.Add(listPanel);
                continue;
            }

            // Ordered list 1.
            if (OrderedListRegex().IsMatch(line)) {
                var listPanel = new StackPanel { Spacing = 5, Margin = new Thickness(4, 0, 0, 0) };
                while (i < lines.Length) {
                    var m = OrderedListRegex().Match(lines[i]);
                    if (!m.Success) break;
                    listPanel.Children.Add(BuildListItem(m.Groups[1].Value + ".", m.Groups[2].Value.Trim()));
                    i++;
                }
                _root.Children.Add(listPanel);
                continue;
            }

            // Paragraph (accumulate consecutive plain lines)
            var paraLines = new List<string> { trimmed };
            i++;
            while (i < lines.Length) {
                var next = lines[i];
                var nextTrim = next.Trim();
                if (string.IsNullOrEmpty(nextTrim)
                    || nextTrim.StartsWith("```", StringComparison.Ordinal)
                    || nextTrim.StartsWith('#')
                    || nextTrim.StartsWith('>')
                    || HorizontalRuleRegex().IsMatch(nextTrim)
                    || UnorderedListRegex().IsMatch(next)
                    || OrderedListRegex().IsMatch(next)
                    || StandaloneImageRegex().IsMatch(nextTrim))
                    break;
                paraLines.Add(nextTrim);
                i++;
            }
            _root.Children.Add(BuildParagraph(string.Join(" ", paraLines)));
        }
    }

    Control BuildHeading(int level, string text) {
        double size = level switch {
            1 => 20,
            2 => 16.5,
            3 => 14.5,
            _ => 13.5
        };
        var tb = new SelectableTextBlock {
            FontSize = size,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, level == 1 ? 2 : 8, 0, 0)
        };
        AppendInlines(tb.Inlines!, text, size, FontWeight.SemiBold, italic: false);
        if (level <= 2) {
            return new StackPanel {
                Spacing = 5,
                Children = {
                    tb,
                    new Border {
                        Height = 1,
                        Opacity = 0.6,
                        [!Border.BackgroundProperty] = this.GetResourceObservable("DividerStrokeColorDefaultBrush").ToBinding()
                    }
                }
            };
        }
        return tb;
    }

    Control BuildParagraph(string text) {
        var tb = new SelectableTextBlock {
            FontSize = 13.5,
            LineSpacing = 4,
            TextWrapping = TextWrapping.Wrap
        };
        AppendInlines(tb.Inlines!, text, 13.5, FontWeight.Normal, italic: false);
        return tb;
    }

    Control BuildListItem(string bullet, string text) {
        var grid = new Grid {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8
        };
        var marker = new TextBlock {
            Text = bullet,
            FontSize = 13.5,
            MinWidth = 14,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Top
        };
        var body = new SelectableTextBlock {
            FontSize = 13.5,
            LineSpacing = 4,
            TextWrapping = TextWrapping.Wrap
        };
        AppendInlines(body.Inlines!, text, 13.5, FontWeight.Normal, italic: false);
        Grid.SetColumn(body, 1);
        grid.Children.Add(marker);
        grid.Children.Add(body);
        return grid;
    }

    Control BuildBlockquote(string text) {
        var tb = new SelectableTextBlock {
            FontSize = 13,
            LineSpacing = 4,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.88
        };
        AppendInlines(tb.Inlines!, text, 13, FontWeight.Normal, italic: false);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("3,*"), ColumnSpacing = 10 };
        var bar = new Border {
            CornerRadius = new CornerRadius(2),
            [!Border.BackgroundProperty] = this.GetResourceObservable("AccentFillColorDefaultBrush").ToBinding()
        };
        Grid.SetColumn(tb, 1);
        grid.Children.Add(bar);
        grid.Children.Add(tb);

        return new Border {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            [!Border.BackgroundProperty] = this.GetResourceObservable("ControlFillColorSecondaryBrush").ToBinding(),
            Child = grid
        };
    }

    Control BuildCodeBlock(string code) => new Border {
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(12, 10),
        BorderThickness = new Thickness(1),
        [!Border.BackgroundProperty] = this.GetResourceObservable("ControlFillColorSecondaryBrush").ToBinding(),
        [!Border.BorderBrushProperty] = this.GetResourceObservable("CardStrokeColorDefaultBrush").ToBinding(),
        Child = new ScrollViewer {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new SelectableTextBlock {
                Text = code,
                FontFamily = MonoFont,
                FontSize = 12.5,
                LineSpacing = 3
            }
        }
    };

    Control? TryBuildImage(string alt, string rawPath) {
        var dir = BaseDirectory;
        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(rawPath))
            return null;
        if (Path.IsPathRooted(rawPath) || rawPath.Contains("..", StringComparison.Ordinal))
            return null;
        var root = Path.GetFullPath(dir);
        if (!root.EndsWith(Path.DirectorySeparatorChar))
            root += Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(dir, rawPath));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            return null;
        try {
            using var stream = File.OpenRead(full);
            var bmp = new Bitmap(stream);
            return new Border {
                CornerRadius = new CornerRadius(6),
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Left,
                MaxHeight = 320,
                Child = new Image {
                    Source = bmp,
                    Stretch = Stretch.Uniform,
                    [ToolTip.TipProperty] = string.IsNullOrWhiteSpace(alt) ? null : alt
                }
            };
        } catch (Exception) {
            return null;
        }
    }

    void AppendInlines(InlineCollection inlines, string text, double fontSize, FontWeight weight, bool italic) {
        int pos = 0;
        foreach (Match m in InlineRegex().Matches(text)) {
            if (m.Index > pos)
                inlines.Add(CreateRun(text[pos..m.Index], fontSize, weight, italic));

            if (m.Groups["code"].Success) {
                var run = new Run($" {m.Groups["code"].Value} ") {
                    FontFamily = MonoFont,
                    FontSize = Math.Max(11.5, fontSize - 1),
                    FontWeight = weight,
                    FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
                    [!TextElement.BackgroundProperty] = this.GetResourceObservable("ControlFillColorSecondaryBrush").ToBinding()
                };
                inlines.Add(run);
            } else if (m.Groups["bold"].Success) {
                AppendInlines(inlines, m.Groups["bold"].Value, fontSize, FontWeight.Bold, italic);
            } else if (m.Groups["italic"].Success) {
                AppendInlines(inlines, m.Groups["italic"].Value, fontSize, weight, italic: true);
            } else if (m.Groups["linkText"].Success) {
                var label = m.Groups["linkText"].Value;
                var url = m.Groups["linkUrl"].Value;
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)) {
                    inlines.Add(CreateLinkInline(label, uri, fontSize, weight, italic));
                } else {
                    AppendInlines(inlines, label, fontSize, weight, italic);
                }
            }

            pos = m.Index + m.Length;
        }
        if (pos < text.Length)
            inlines.Add(CreateRun(text[pos..], fontSize, weight, italic));
    }

    static Run CreateRun(string text, double fontSize, FontWeight weight, bool italic) => new(text) {
        FontSize = fontSize,
        FontWeight = weight,
        FontStyle = italic ? FontStyle.Italic : FontStyle.Normal
    };

    InlineUIContainer CreateLinkInline(string label, Uri uri, double fontSize, FontWeight weight, bool italic) {
        var linkText = new TextBlock {
            Text = label,
            FontSize = fontSize,
            FontWeight = weight,
            FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
            TextDecorations = TextDecorations.Underline,
            Cursor = HandCursor,
            VerticalAlignment = VerticalAlignment.Bottom,
            [!TextBlock.ForegroundProperty] = this.GetResourceObservable("AccentTextFillColorPrimaryBrush").ToBinding(),
            [ToolTip.TipProperty] = uri.AbsoluteUri
        };
        linkText.PointerPressed += (_, e) => {
            if (!e.GetCurrentPoint(linkText).Properties.IsLeftButtonPressed)
                return;
            e.Handled = true;
            try {
                Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
            } catch (Exception) { }
        };
        return new InlineUIContainer(linkText) {
            BaselineAlignment = BaselineAlignment.TextBottom
        };
    }

    [GeneratedRegex(@"^(#{1,4})\s+(.+)$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^([-*_])\1{2,}$")]
    private static partial Regex HorizontalRuleRegex();

    [GeneratedRegex(@"^\s*[-*+]\s+(.+)$")]
    private static partial Regex UnorderedListRegex();

    [GeneratedRegex(@"^\s*(\d+)\.\s+(.+)$")]
    private static partial Regex OrderedListRegex();

    [GeneratedRegex(@"^!\[([^\]]*)\]\(([^)]+)\)$")]
    private static partial Regex StandaloneImageRegex();

    [GeneratedRegex(@"`(?<code>[^`]+)`|\*\*(?<bold>.+?)\*\*|\*(?<italic>[^*]+)\*|\[(?<linkText>[^\]]+)\]\((?<linkUrl>[^)]+)\)")]
    private static partial Regex InlineRegex();
}
