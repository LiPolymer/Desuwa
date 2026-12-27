using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Editing;

internal sealed record TemplateChoice(string Label, string Detail, string Source, TemplateTokenTone Tone) {
    public bool IsAccent => Tone == TemplateTokenTone.Accent;
}

public sealed partial class TemplateTextBox {
    readonly Dictionary<Guid, string> _names = [];
    readonly List<SceneVariable> _observed = [];
    IReadOnlyList<SceneVariable> _variables = [];
    Popup? _popup;
    ListBox _choices = null!;
    TextBlock? _emptyHint;
    Button? _insertButton;
    int _start, _end;
    bool _filtering;

    public IReadOnlyList<TemplateSuggestion> Suggestions { get; set; } = [];
    public IReadOnlyList<SceneVariable> Variables {
        get => _variables;
        set {
            if (ReferenceEquals(value, _variables)) return;
            Unsubscribe();
            _variables = value;
            if (this.IsAttachedToVisualTree()) Subscribe();
            else RefreshNames();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        Subscribe();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        CloseCompletion();
        Unsubscribe();
        base.OnDetachedFromVisualTree(e);
    }

    void Subscribe() {
        if (_variables is INotifyCollectionChanged collection) collection.CollectionChanged += CollectionChanged;
        ObserveNames();
    }

    void Unsubscribe() {
        if (_variables is INotifyCollectionChanged collection) collection.CollectionChanged -= CollectionChanged;
        foreach (var variable in _observed) variable.PropertyChanged -= VariableChanged;
        _observed.Clear();
    }

    void CollectionChanged(object? sender, NotifyCollectionChangedEventArgs args) {
        Unsubscribe();
        Subscribe();
    }

    void ObserveNames() {
        foreach (var variable in _variables) {
            variable.PropertyChanged += VariableChanged;
            _observed.Add(variable);
        }
        RefreshNames();
    }

    void VariableChanged(object? sender, PropertyChangedEventArgs args) {
        if (args.PropertyName is nameof(SceneVariable.Name) or nameof(SceneVariable.Kind)) RefreshNames();
    }

    void RefreshNames() {
        CloseCompletion();
        _names.Clear();
        foreach (var v in _variables) _names[v.Id] = v.Name;
        RefreshProjection();
    }

    void AttachCompletion(INameScope scope) {
        CloseCompletion();
        if (_insertButton != null) _insertButton.Click -= OnInsertButtonClick;
        _popup = scope.Get<Popup>("Suggestions");
        _popup.PlacementTarget = this;
        _choices = scope.Get<ListBox>("Choices");
        _emptyHint = scope.Find<TextBlock>("EmptyHint");
        _insertButton = scope.Find<Button>("PART_InsertButton");
        if (_insertButton != null) _insertButton.Click += OnInsertButtonClick;
        _choices.AddHandler(PointerPressedEvent, (_, e) => {
            if (!e.GetCurrentPoint(_choices).Properties.IsLeftButtonPressed || e.Source is not Visual visual ||
                visual.FindAncestorOfType<ListBoxItem>(true)?.DataContext is not TemplateChoice choice) return;
            e.Handled = true;
            Complete(choice);
        }, RoutingStrategies.Tunnel);
    }

    void OnInsertButtonClick(object? sender, RoutedEventArgs e) {
        if (IsReadOnly || !IsEnabled) return;
        if (_popup?.IsOpen == true) {
            CloseCompletion();
            return;
        }
        Focus();
        Suggest(manual: true);
    }

    internal void CloseCompletion() {
        if (_popup?.IsOpen == true) _popup.IsOpen = false;
    }

    protected override void OnLostFocus(FocusChangedEventArgs e) {
        CloseCompletion();
        EndEditToken();
        base.OnLostFocus(e);
    }

    protected override void OnTextInput(TextInputEventArgs e) {
        if (!e.Handled && !Composing && e.Text == "}" && _popup?.IsOpen == true && _choices.SelectedItem is TemplateChoice choice &&
            _start < CaretIndex && Map.Source[_start] == '{' &&
            choice.Label.Equals(Map.Source[(_start + 1)..CaretIndex], StringComparison.OrdinalIgnoreCase) &&
            !_choices.Items.OfType<TemplateChoice>().Any(c => c != choice && c.Label.Equals(choice.Label, StringComparison.OrdinalIgnoreCase))) {
            Complete(choice);
            e.Handled = true;
            return;
        }
        var before = Text;
        _filtering = true;
        try { base.OnTextInput(e); }
        finally { _filtering = false; }
        if (Text != before) Suggest(false);
    }

    bool HandleCompletion(KeyEventArgs e) {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Space) {
            Suggest(true);
            return true;
        }
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.W && SelectionStart == SelectionEnd &&
            (Map.At(CaretIndex) ?? Map.At(CaretIndex - 1)) is { } atom) {
            SelectionStart = atom.Start;
            SelectionEnd = atom.End;
            return true;
        }
        if (_popup?.IsOpen != true || e.KeyModifiers != KeyModifiers.None) return false;
        switch (e.Key) {
            case Key.Escape: CloseCompletion(); return true;
            case Key.Down: case Key.Up: case Key.PageDown: case Key.PageUp:
                if (_choices.ItemCount == 0) return true;
                int delta = e.Key is Key.PageUp or Key.PageDown ? 6 : 1;
                int index = _choices.SelectedIndex + (e.Key is Key.Up or Key.PageUp ? -delta : delta);
                _choices.SelectedIndex = delta == 1 ? (index + _choices.ItemCount) % _choices.ItemCount : Math.Clamp(index, 0, _choices.ItemCount - 1);
                _choices.ScrollIntoView(_choices.SelectedIndex);
                return true;
            case Key.Enter: case Key.Tab:
                if (_choices.SelectedItem is not TemplateChoice choice) return false;
                Complete(choice);
                return true;
        }
        return false;
    }

    void Complete(TemplateChoice choice) {
        CloseCompletion();
        _editStart = _editEnd = -1;
        Replace(_start, _end, choice.Source);
    }

    void Suggest(bool manual) {
        if (!IsFocused || Composing || IsReadOnly || _popup == null || !ShowMatches(manual))
            CloseCompletion();
    }

    bool ShowMatches(bool manual) {
        if (_editStart >= 0 && !manual) return false;
        _start = Math.Min(SelectionStart, SelectionEnd);
        _end = Math.Max(SelectionStart, SelectionEnd);
        var source = Map.Source;
        string prefix = "";
        if (_start == _end) {
            int open = source.AsSpan(0, _start).LastIndexOfAny("{}\r\n");
            if (open >= 0 && source[open] == '{') {
                prefix = source[(open + 1).._start];
                _start = open;
                int closing = source.AsSpan(_end).IndexOfAny("{}\r\n");
                if (closing >= 0 && source[_end + closing] == '}') _end += closing + 1;
            } else if (!manual) return false;
        } else if (!manual) return false;

        var matches = new List<(int Rank, int Group, TemplateChoice Entry)>();
        int Rank(string label) {
            int index = label.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            return index < 0 ? 3 : index > 0 ? 2 : label.Length == prefix.Length ? 0 : 1;
        }

        foreach (var v in _variables) {
            if (v.Kind == DriverValueKind.Resource) continue;
            int rank = Rank(v.Name);
            if (rank == 3) continue;
            matches.Add((rank, 0, new(v.Name, FormatVariableDetail(v), TemplateText.Token(v.Id), TemplateTokenTone.Accent)));
        }

        void CollectSuggestions(IEnumerable<TemplateSuggestion> items, int group) {
            foreach (var item in items) {
                int rank = Math.Min(Rank(item.Label), Rank(item.Text.Trim('{', '}')));
                if (rank >= 3) continue;
                string detail = item.Preview?.Invoke() is { Length: > 0 } preview ? preview : item.Text;
                matches.Add((rank, group, new(item.Label, detail, item.Text, TemplateTokenTone.Neutral)));
            }
        }

        for (int i = 0; i < _dialects.Count; i++) {
            var dialect = _dialects[i];
            if (!dialect.Suggestions.IsDefaultOrEmpty)
                CollectSuggestions(dialect.Suggestions, i + 1);
        }
        if (Suggestions.Count > 0)
            CollectSuggestions(Suggestions, _dialects.Count + 1);

        double popupWidth = Math.Clamp(Bounds.Width > 0 ? Bounds.Width : 260, 220, 320);
        _choices.Width = popupWidth;

        if (matches.Count == 0) {
            if (!manual || _emptyHint == null) return false;
            _choices.ItemsSource = Array.Empty<TemplateChoice>();
            _choices.IsVisible = false;
            _emptyHint.IsVisible = true;
        } else {
            if (_emptyHint != null) _emptyHint.IsVisible = false;
            _choices.IsVisible = true;
            _choices.ItemsSource = matches
                .OrderBy(m => m.Rank)
                .ThenBy(m => m.Group)
                .Select(m => m.Entry)
                .ToArray();
            _choices.SelectedIndex = 0;
        }

        UpdateLayout();
        var caret = Presenter.CursorRectangle;
        var anchor = Presenter.TextLayout.HitTestTextPosition(_start);
        var point = Presenter.TranslatePoint(new Point(anchor.Y < caret.Top - 1 ? caret.X : anchor.X, caret.Bottom), this) ?? default;
        _popup!.PlacementRect = new Rect(point, new Size(1, 4));
        _popup.IsOpen = true;
        if (matches.Count > 0) _choices.ScrollIntoView(0);
        return true;
    }

    static string FormatVariableDetail(SceneVariable v) {
        string kind = v.Kind switch {
            DriverValueKind.Number => "数值",
            DriverValueKind.Bool => "布尔",
            DriverValueKind.String => "文本",
            DriverValueKind.Vector2 => "向量",
            _ => "颜色"
        };
        string? preview = v.Kind switch {
            DriverValueKind.Number => v.Value.AsNumber().ToString("0.##", CultureInfo.InvariantCulture),
            DriverValueKind.Bool => v.Value.AsBool() ? "开" : "关",
            DriverValueKind.String => v.Value.AsString() is { Length: > 0 } s ? (s.Length > 12 ? s[..12] + "…" : s) : null,
            DriverValueKind.Color => v.Value.AsColor().ToString(),
            _ => null
        };
        return preview != null ? $"{kind} · {preview}" : kind;
    }
}
