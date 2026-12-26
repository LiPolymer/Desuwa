using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Editing;

internal sealed record TemplateChoice(string Label, string Detail, string Source);

public sealed partial class TemplateTextBox {
    readonly Dictionary<Guid, string> _names = [];
    readonly List<SceneVariable> _observed = [];
    IReadOnlyList<SceneVariable> _variables = [];
    Popup? _popup;
    ListBox _choices = null!;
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
        _popup = scope.Get<Popup>("Suggestions");
        _popup.PlacementTarget = this;
        _choices = scope.Get<ListBox>("Choices");
        _choices.AddHandler(PointerPressedEvent, (_, e) => {
            if (!e.GetCurrentPoint(_choices).Properties.IsLeftButtonPressed || e.Source is not Visual visual ||
                visual.FindAncestorOfType<ListBoxItem>(true)?.DataContext is not TemplateChoice choice) return;
            e.Handled = true;
            Complete(choice);
        }, RoutingStrategies.Tunnel);
    }

    internal void CloseCompletion() {
        if (_popup?.IsOpen == true) _popup.IsOpen = false;
    }

    protected override void OnLostFocus(FocusChangedEventArgs e) {
        CloseCompletion();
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
        Replace(_start, _end, choice.Source);
    }

    void Suggest(bool manual) {
        if (!IsFocused || Composing || IsReadOnly || _popup == null || !ShowMatches(manual))
            CloseCompletion();
    }

    bool ShowMatches(bool manual) {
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

        var matches = new List<(int Rank, TemplateChoice Entry)>();
        int Rank(string label) {
            int index = label.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            return index < 0 ? 3 : index > 0 ? 2 : label.Length == prefix.Length ? 0 : 1;
        }
        foreach (var v in _variables) {
            if (v.Kind == DriverValueKind.Resource) continue;
            int rank = Rank(v.Name);
            if (rank == 3) continue;
            string kind = v.Kind switch {
                DriverValueKind.Number => "数值", DriverValueKind.Bool => "布尔", DriverValueKind.String => "文本",
                DriverValueKind.Vector2 => "向量", _ => "颜色"
            };
            matches.Add((rank, new(v.Name, kind, TemplateText.Token(v.Id))));
        }
        foreach (var item in Suggestions) {
            int rank = Math.Min(Rank(item.Label), Rank(item.Text.Trim('{', '}')));
            if (rank < 3) matches.Add((rank, new(item.Label, item.Text, item.Text)));
        }
        if (matches.Count == 0) return false;
        _choices.ItemsSource = matches.OrderBy(m => m.Rank).Select(m => m.Entry).ToArray();
        _choices.SelectedIndex = 0;
        UpdateLayout();
        var caret = Presenter.CursorRectangle;
        var anchor = Presenter.TextLayout.HitTestTextPosition(_start);
        var point = Presenter.TranslatePoint(new Point(anchor.Y < caret.Top - 1 ? caret.X : anchor.X, caret.Bottom), this) ?? default;
        _popup!.PlacementRect = new Rect(point, new Size(1, 4));
        _popup.IsOpen = true;
        _choices.ScrollIntoView(0);
        return true;
    }
}
