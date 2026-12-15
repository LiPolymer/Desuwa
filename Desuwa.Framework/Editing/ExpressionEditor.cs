using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.Utilities;
using Desuwa.Framework.Expressions;

namespace Desuwa.Framework.Editing;

public sealed class ExpressionEditor : StackPanel {
    readonly SceneExpressions _scope;
    readonly ExpressionType _expected;
    readonly Func<ExpressionNode, string?> _commit;
    readonly bool _template;
    readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = .85 };
    readonly ListBox _choices = new() {
        MaxHeight = 154, IsVisible = false, Focusable = false,
        ItemTemplate = new FuncDataTemplate<ExpressionLanguage.Suggestion>((item, _) =>
            new StackPanel { Spacing = 2, Children = {
                new TextBlock { Text = item.Label, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = item.Detail, FontSize = 11, Opacity = .7 }
            } })
    };
    readonly Button _apply = new() { Content = "应用表达式" };
    ExpressionLanguage.Completion _completion;
    bool _settingText;
    string? _dismissedText;
    bool _refreshQueued;

    public TextBox Input { get; }

    public ExpressionEditor(SceneExpressions scope, ExpressionType expected, ExpressionNode? initial,
        Func<ExpressionNode, string?> commit, bool template = false) {
        _scope = scope;
        _expected = expected;
        _commit = commit;
        _template = template;
        Spacing = 8;
        Input = new TextBox {
            AcceptsReturn = template, TextWrapping = template ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Stretch, MinHeight = template ? 76 : 38,
            PlaceholderText = template ? "在 { } 里插入变量或表达式…" : "输入变量、函数或数值…",
            Template = MakeTemplate(template)
        };
        AutomationProperties.SetName(Input, "表达式");
        AutomationProperties.SetName(_choices, "表达式补全");
        AutomationProperties.SetName(_message, "表达式状态");
        Input.TextChanged += (_, _) => {
            if (_settingText) return;
            QueueRefresh();
        };
        Input.PropertyChanged += (_, e) => {
            if (e.Property == TextBox.CaretIndexProperty && !_settingText)
                QueueRefresh();
        };
        Input.AddHandler(KeyDownEvent, OnEditorKey, RoutingStrategies.Tunnel);
        _choices.AddHandler(PointerReleasedEvent, (_, e) => {
            if (e.Source is Control c && c.FindAncestorOfType<ListBoxItem>() is ListBoxItem item
                && item.Content is ExpressionLanguage.Suggestion suggestion) {
                Insert(suggestion);
                e.Handled = true;
            }
        }, handledEventsToo: true);
        _apply.Click += (_, _) => Commit();
        var help = new TextBlock {
            Text = "Ctrl+空格 补全   ·   Ctrl+Enter 应用",
            FontSize = 11, Opacity = .65, VerticalAlignment = VerticalAlignment.Center
        };
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        Grid.SetColumn(_apply, 1);
        footer.Children.Add(help);
        footer.Children.Add(_apply);
        Children.Add(Input);
        Children.Add(_choices);
        Children.Add(_message);
        Children.Add(footer);
        Refresh(initial);
    }

    /// <summary>Replace the editor draft with a committed or graphically edited expression.</summary>
    public void Refresh(ExpressionNode? expression) {
        _settingText = true;
        Input.Text = expression == null ? "" : ExpressionLanguage.Print(expression, _scope, _template);
        Input.CaretIndex = Input.Text.Length;
        _settingText = false;
        Dismiss();
        Report(null);
        _apply.IsEnabled = Input.Text.Length != 0 || _template;
    }

    void QueueRefresh() {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.UIThread.Post(() => {
            _refreshQueued = false;
            _apply.IsEnabled = !string.IsNullOrWhiteSpace(Input.Text) || _template;
            Report(null);
            if (_dismissedText != Input.Text && Input.IsFocused && !_settingText && !CompositionActive)
                Suggest(explicitRequest: false);
        }, DispatcherPriority.Background);
    }

    bool CompositionActive => Input.GetVisualDescendants().OfType<TextPresenter>()
        .Any(x => !string.IsNullOrEmpty(x.PreeditText));

    void Suggest(bool explicitRequest) {
        var source = Input.Text ?? "";
        int caret = Input.CaretIndex;
        if (CompositionActive || !explicitRequest && (caret == 0 || Input.SelectionStart != Input.SelectionEnd
            || !char.IsLetterOrDigit(source[caret - 1]) && source[caret - 1] is not ('_' or '{' or '(' or '（' or ',' or '，'))) {
            _choices.IsVisible = false;
            return;
        }
        _completion = ExpressionLanguage.Complete(source, caret, _scope, _expected, _template);
        _choices.ItemsSource = _completion.Items;
        _choices.IsVisible = _completion.Items.Count != 0;
        _choices.SelectedIndex = _choices.IsVisible ? 0 : -1;
    }

    void Dismiss() {
        _dismissedText = Input.Text;
        _choices.IsVisible = false;
    }

    void Insert(ExpressionLanguage.Suggestion choice) {
        int start = _completion.Start;
        _settingText = true;
        if (!Input.IsFocused) Input.Focus();
        Input.SelectionStart = start;
        Input.SelectionEnd = start + _completion.Length;
        Input.SelectedText = choice.Insert;
        Input.CaretIndex = start + choice.Insert.Length;
        _settingText = false;
        Dismiss();
        if (choice.Insert.EndsWith('(')) {
            _dismissedText = null;
            Suggest(explicitRequest: true);
        }
    }

    void OnEditorKey(object? sender, KeyEventArgs e) {
        if (CompositionActive) return;
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control) {
            _dismissedText = null;
            Suggest(explicitRequest: true);
        } else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control) {
            Commit();
        } else if (_choices.IsVisible && e.KeyModifiers == KeyModifiers.None) {
            switch (e.Key) {
                case Key.Escape: Dismiss(); break;
                case Key.Up or Key.Down:
                    int delta = e.Key == Key.Up ? -1 : 1;
                    _choices.SelectedIndex = Math.Clamp(_choices.SelectedIndex + delta, 0, _completion.Items.Count - 1);
                    _choices.ScrollIntoView(_choices.SelectedIndex);
                    break;
                case Key.Tab or Key.Enter when _choices.SelectedItem is ExpressionLanguage.Suggestion item:
                    Insert(item);
                    break;
                default: return;
            }
        } else {
            return;
        }
        e.Handled = true;
    }

    void Report(string? error) {
        _message.Text = error;
        _message.IsVisible = error != null;
    }

    void Commit() {
        if (!ExpressionLanguage.TryParse(Input.Text ?? "", _scope, _expected, out var expression, out var error, _template)) {
            Report(error);
            return;
        }
        error = _commit(expression!);
        if (error != null) {
            Report(error);
            return;
        }
        Dismiss();
        Report(null);
    }

    static FuncControlTemplate<TextBox> MakeTemplate(bool template) => new((box, scope) => {
        var presenter = new HighlightPresenter(template) { Name = "PART_TextPresenter" };
        void Bind(AvaloniaProperty target, AvaloniaProperty source) =>
            presenter.Bind(target, new Binding(source.Name) { Source = box });
        Bind(TextPresenter.TextProperty, TextBox.TextProperty);
        Bind(TextPresenter.SelectionStartProperty, TextBox.SelectionStartProperty);
        Bind(TextPresenter.SelectionEndProperty, TextBox.SelectionEndProperty);
        Bind(TextPresenter.CaretIndexProperty, TextBox.CaretIndexProperty);
        Bind(TextPresenter.SelectionBrushProperty, TextBox.SelectionBrushProperty);
        Bind(TextPresenter.SelectionForegroundBrushProperty, TextBox.SelectionForegroundBrushProperty);
        Bind(TextPresenter.CaretBrushProperty, TextBox.CaretBrushProperty);
        Bind(TextPresenter.TextWrappingProperty, TextBox.TextWrappingProperty);
        scope.Register(presenter.Name, presenter);

        var scroll = new ScrollViewer {
            Name = "PART_ScrollViewer", Content = presenter, Focusable = false, MaxHeight = 164,
            HorizontalScrollBarVisibility = template ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = template ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled
        };
        scope.Register(scroll.Name, scroll);
        var placeholder = new TextBlock {
            Opacity = .54, IsHitTestVisible = false, TextWrapping = TextWrapping.Wrap
        };
        placeholder.Bind(TextBlock.TextProperty, box.GetObservable(TextBox.PlaceholderTextProperty));
        placeholder.Bind(IsVisibleProperty, new Binding(nameof(TextBox.Text)) {
            Source = box, Converter = new FuncValueConverter<string?, bool>(string.IsNullOrEmpty)
        });
        var border = new Border {
            Padding = new Thickness(9, 6), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
            Child = new Grid { Children = { scroll, placeholder } }
        };
        border.Bind(Border.BackgroundProperty, box.GetObservable(TextBox.BackgroundProperty));
        border.Bind(Border.BorderBrushProperty, box.GetObservable(TextBox.BorderBrushProperty));
        return border;
    });

    sealed class HighlightPresenter(bool template) : TextPresenter {
        static readonly IBrush LightNumber = Brush.Parse("#6643AC");
        static readonly IBrush LightString = Brush.Parse("#126545");
        static readonly IBrush LightName = Brush.Parse("#1B5E96");
        static readonly IBrush DarkNumber = Brush.Parse("#C8ACF6");
        static readonly IBrush DarkString = Brush.Parse("#92E1B4");
        static readonly IBrush DarkName = Brush.Parse("#9CCEFF");

        protected override TextLayout CreateTextLayout() {
            var layout = base.CreateTextLayout();
            var text = Text;
            // During composition and selection, Avalonia owns all runs and hit testing.
            if (string.IsNullOrEmpty(text) || !string.IsNullOrEmpty(PreeditText) || SelectionStart != SelectionEnd)
                return layout;
            var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
            bool dark = ActualThemeVariant == ThemeVariant.Dark;
            var spans = new List<ValueSpan<TextRunProperties>>();
            foreach (var token in ExpressionLanguage.Tokens(text, template)) {
                var brush = token.Kind switch {
                    ExpressionLanguage.Kind.Number => dark ? DarkNumber : LightNumber,
                    ExpressionLanguage.Kind.String => dark ? DarkString : LightString,
                    ExpressionLanguage.Kind.Name => dark ? DarkName : LightName,
                    _ => null
                };
                if (brush != null)
                    spans.Add(new ValueSpan<TextRunProperties>(token.Start, token.Length, new GenericTextRunProperties(typeface, FontSize, foregroundBrush: brush)));
            }
            return new TextLayout(text, typeface, FontSize, Foreground, TextAlignment, TextWrapping,
                flowDirection: FlowDirection, maxWidth: layout.MaxWidth, maxHeight: layout.MaxHeight,
                lineHeight: layout.LineHeight, letterSpacing: layout.LetterSpacing, fontFeatures: FontFeatures,
                textStyleOverrides: spans);
        }
    }
}
