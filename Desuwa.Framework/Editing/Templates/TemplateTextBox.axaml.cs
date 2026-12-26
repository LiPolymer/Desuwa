using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Editing;

public sealed partial class TemplateTextBox : TextBox {
    static readonly DataFormat<string> SourceFormat = DataFormat.CreateStringApplicationFormat("Desuwa.TemplateText");
    internal Projection Map { get; private set; } = new("", []);
    internal ProjectedTextPresenter Presenter { get; private set; } = null!;
    public event Action<string>? ClipboardError;
    internal bool Composing => !string.IsNullOrEmpty(Presenter?.PreeditText);
    int _direction;
    bool _doubleClick;

    protected override Type StyleKeyOverride => typeof(TextBox);

    public TemplateTextBox() {
        InitializeComponent();
        CopyingToClipboard += CopyOrCut;
        CuttingToClipboard += CopyOrCut;
        PastingFromClipboard += PasteReference;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e) {
        base.OnApplyTemplate(e);
        Presenter = e.NameScope.Get<ProjectedTextPresenter>("PART_TextPresenter");
        AttachCompletion(e.NameScope);
    }

    internal void RefreshProjection() {
        var source = Text ?? "";
        var refs = TemplateText.Parse(source);
        var atoms = new Atom[refs.Length];
        for (int i = 0; i < refs.Length; i++) {
            var reference = refs[i];
            string? name = _names.GetValueOrDefault(reference.Id);
            atoms[i] = new(reference.Start, TemplateText.Length, name ?? "缺失变量", name == null);
        }
        Map = new(source, atoms);
        Presenter?.Refresh();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        if (!_filtering && (change.Property == TextProperty || change.Property == CaretIndexProperty ||
            change.Property == SelectionStartProperty || change.Property == SelectionEndProperty ||
            change.Property == IsReadOnlyProperty)) CloseCompletion();
        if (change.Property == TextProperty) RefreshProjection();
        base.OnPropertyChanged(change);
        if (Map is not { Atoms.Count: > 0 }) return;
        if (change.Property == CaretIndexProperty || change.Property == SelectionStartProperty ||
            change.Property == SelectionEndProperty) {
            var property = (StyledProperty<int>)change.Property;
            int value = GetValue(property);
            int direction = _direction;
            if (direction == 0 && property != CaretIndexProperty && SelectionStart != SelectionEnd)
                direction = property == SelectionStartProperty ? Math.Sign(value - SelectionEnd) : Math.Sign(value - SelectionStart);
            int snapped = Map.Snap(value, direction);
            if (snapped != value) SetCurrentValue(property, snapped);
        }
    }

    internal void Replace(int start, int end, string value) {
        if (IsReadOnly || Composing) return;
        SelectionStart = Map.Snap(start, -1);
        SelectionEnd = Map.Snap(end, 1);
        SelectedText = value;
    }

    protected override void OnKeyDown(KeyEventArgs e) {
        if (!e.Handled && !Composing && !IsReadOnly && HandleCompletion(e)) {
            e.Handled = true;
            return;
        }
        if (!e.Handled && !Composing && e.Key == Key.Back && _popup?.IsOpen == true) {
            _filtering = true;
            try { base.OnKeyDown(e); }
            finally { _filtering = false; }
            Suggest(false);
            return;
        }
        if (e.Handled || Composing || Map.Atoms.Count == 0) {
            base.OnKeyDown(e);
            return;
        }
        bool backward = e.Key is Key.Left or Key.Back;
        bool delete = e.Key is Key.Back or Key.Delete;
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if ((delete || e.Key is Key.Left or Key.Right) && (e.KeyModifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) == 0) {
            int position = SelectionEnd;
            bool empty = SelectionStart == position;
            bool extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var adjacent = Map.At(backward ? position - 1 : position);
            if (adjacent is { } token && (empty || extend && !delete)) {
                int target = backward ? token.Start : token.End;
                if (delete && !IsReadOnly) Replace(token.Start, token.End, "");
                else if (!delete && extend) SelectionEnd = target;
                else if (!delete) CaretIndex = target;
                e.Handled = true;
                return;
            }
            if (control) _direction = backward ? -1 : 1;
        }
        try { base.OnKeyDown(e); }
        finally { _direction = 0; }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e) {
        CloseCompletion();
        _doubleClick = false;
        if (!Composing && e.ClickCount == 2 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) {
            var point = e.GetPosition(Presenter);
            var layout = Presenter.TextLayout;
            var hit = layout.HitTestPoint(point);
            if (Map.At(hit.CharacterHit.FirstCharacterIndex) is { } token &&
                layout.HitTestTextRange(token.Start, token.Length).Any(r => r.Contains(point))) {
                Focus();
                SelectionStart = token.Start;
                SelectionEnd = token.End;
                _doubleClick = e.Handled = true;
                return;
            }
        }
        base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        if (_doubleClick) {
            _doubleClick = false;
            e.Handled = true;
        } else base.OnPointerReleased(e);
    }

    internal DataTransfer TransferSelection() {
        int start = Math.Min(SelectionStart, SelectionEnd), end = Math.Max(SelectionStart, SelectionEnd);
        var item = new DataTransferItem();
        item.Set(DataFormat.Text, Map.Display(start, end, a => $"{{{a.Label}}}"));
        item.Set(SourceFormat, SelectedText);
        var transfer = new DataTransfer();
        transfer.Add(item);
        return transfer;
    }

    async void CopyOrCut(object? sender, RoutedEventArgs e) {
        if (e.Handled || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard ||
            Map.Next(Math.Min(SelectionStart, SelectionEnd)) == Map.Next(Math.Max(SelectionStart, SelectionEnd))) return;
        e.Handled = true;
        var before = (Text, SelectionStart, SelectionEnd);
        try {
            await clipboard.SetDataAsync(TransferSelection());
            if (e.RoutedEvent == CuttingToClipboardEvent && before == (Text, SelectionStart, SelectionEnd) && !Composing && !IsReadOnly)
                SelectedText = "";
        } catch (Exception ex) when (ex is IOException or COMException) { ClipboardError?.Invoke(ex.Message); }
    }

    async void PasteReference(object? sender, RoutedEventArgs e) {
        if (e.Handled || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        e.Handled = true;
        if (IsReadOnly || Composing) return;
        var before = (Text, SelectionStart, SelectionEnd);
        try {
            using var data = await clipboard.TryGetDataAsync();
            if (data != null && await ReadTransfer(data) is { Length: > 0 } text &&
                before == (Text, SelectionStart, SelectionEnd) && !Composing && !IsReadOnly) SelectedText = text;
        } catch (Exception ex) when (ex is IOException or COMException) { ClipboardError?.Invoke(ex.Message); }
    }

    internal static async Task<string?> ReadTransfer(IAsyncDataTransfer data) =>
        await data.TryGetValueAsync(SourceFormat) ?? await data.TryGetTextAsync();
}
