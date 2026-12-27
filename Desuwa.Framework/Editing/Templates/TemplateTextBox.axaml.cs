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
    public bool IsEditingToken => _editStart >= 0;

    IReadOnlyList<TemplateDialect> _dialects = [];
    string _lastSource = "";
    int _direction;
    int _editStart = -1;
    int _editEnd = -1;
    bool _updatingSelection;
    bool _doubleClick;
    Atom? _hoveredAtom;
    object? _defaultTip;
    bool _hasDefaultTip;

    public IReadOnlyList<TemplateDialect> Dialects {
        get => _dialects;
        set {
            var next = value ?? [];
            if (ReferenceEquals(next, _dialects)) return;
            _dialects = next;
            RefreshProjection();
        }
    }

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
        List<Atom>? atoms = refs.Length > 0 ? new(refs.Length) : null;
        for (int i = 0; i < refs.Length; i++) {
            var reference = refs[i];
            string? name = _names.GetValueOrDefault(reference.Id);
            atoms!.Add(new(
                reference.Start,
                TemplateText.Length,
                name ?? "缺失变量",
                Tone: name == null ? TemplateTokenTone.Critical : TemplateTokenTone.Accent,
                PreserveRawOnCopy: false,
                Description: name == null ? "缺失变量（原变量已被删除）· 双击选中可替换" : $"变量：{name} · 双击选中后可替换"));
        }

        if (_dialects.Count > 0 && source.Length > 0) {
            for (int d = 0; d < _dialects.Count; d++) {
                var parser = _dialects[d].ParseTokens;
                if (parser == null) continue;
                foreach (var token in parser(source)) {
                    if (token.Start < 0 || token.Length <= 0 || token.End > source.Length)
                        continue;
                    if (_editStart >= 0 && token.Start < _editEnd && _editStart < token.End)
                        continue;
                    if (atoms != null && Overlaps(atoms, token.Start, token.End))
                        continue;
                    atoms ??= [];
                    atoms.Add(new(
                        token.Start,
                        token.Length,
                        token.Label,
                        Tone: token.Tone,
                        Detail: token.Detail,
                        EditableStart: token.EditableStart,
                        EditableLength: token.EditableLength,
                        PreserveRawOnCopy: true,
                        Description: token.Description));
                }
            }
        }

        if (atoms is { Count: > 1 })
            atoms.Sort(static (a, b) => a.Start.CompareTo(b.Start));

        Map = new(source, atoms ?? (IReadOnlyList<Atom>)[]);
        Presenter?.Refresh();
    }

    static bool Overlaps(List<Atom> atoms, int start, int end) {
        for (int i = 0; i < atoms.Count; i++) {
            var a = atoms[i];
            if (start < a.End && a.Start < end) return true;
        }
        return false;
    }

    public bool TryBeginEditTokenAt(int offset, bool selectEditableRange = true) {
        if (IsReadOnly || Composing) return false;
        if (Map.At(offset) is not { IsEditable: true } token) return false;
        UnpackEditableAtom(token, selectEditableRange);
        return true;
    }

    public void EndEditToken(bool placeCaretAfter = false) {
        if (_editStart < 0) return;
        int after = Math.Clamp(_editEnd, 0, (Text ?? "").Length);
        _editStart = _editEnd = -1;
        RefreshProjection();
        if (placeCaretAfter) {
            _updatingSelection = true;
            try {
                SelectionStart = after;
                SelectionEnd = after;
                CaretIndex = after;
            } finally {
                _updatingSelection = false;
            }
        }
    }

    void UnpackEditableAtom(Atom token, bool selectEditableRange) {
        _updatingSelection = true;
        try {
            _editStart = token.Start;
            _editEnd = token.End;
            RefreshProjection();
            if (selectEditableRange) {
                int selStart = token.EditableStart;
                int selEnd = token.EditableStart + token.EditableLength;
                CaretIndex = selEnd;
                SelectionStart = selStart;
                SelectionEnd = selEnd;
            } else {
                int pos = Math.Clamp(token.EditableStart + token.EditableLength, token.Start, token.End);
                CaretIndex = pos;
                SelectionStart = pos;
                SelectionEnd = pos;
            }
        } finally {
            _updatingSelection = false;
        }
    }

    void RefoldUnpackedIfNeeded() {
        if (_editStart < 0 || _updatingSelection) return;
        int len = (Text ?? "").Length;
        if (_editEnd > len || _editEnd <= _editStart) {
            _editStart = _editEnd = -1;
            RefreshProjection();
            return;
        }
        int lo = Math.Min(SelectionStart, SelectionEnd);
        int hi = Math.Max(SelectionStart, SelectionEnd);
        if (CaretIndex < _editStart || CaretIndex > _editEnd || lo < _editStart || hi > _editEnd) {
            _editStart = _editEnd = -1;
            RefreshProjection();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        if (!_filtering && (change.Property == TextProperty || change.Property == CaretIndexProperty ||
            change.Property == SelectionStartProperty || change.Property == SelectionEndProperty ||
            change.Property == IsReadOnlyProperty)) CloseCompletion();

        if (change.Property == TextProperty) {
            var nextText = Text ?? "";
            if (_editStart >= 0) {
                int delta = nextText.Length - _lastSource.Length;
                int nextEnd = _editEnd + delta;
                if (nextEnd <= _editStart || nextEnd > nextText.Length)
                    _editStart = _editEnd = -1;
                else
                    _editEnd = nextEnd;
            }
            _lastSource = nextText;
            RefreshProjection();
        }

        base.OnPropertyChanged(change);

        if (_updatingSelection) return;

        if (change.Property == CaretIndexProperty || change.Property == SelectionStartProperty ||
            change.Property == SelectionEndProperty) {
            RefoldUnpackedIfNeeded();
        }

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
        if (!e.Handled && !Composing && _editStart >= 0 &&
            e.KeyModifiers == KeyModifiers.None && e.Key is Key.Escape or Key.Enter) {
            EndEditToken(placeCaretAfter: true);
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
                if (delete && !IsReadOnly) {
                    if (backward && token.IsEditable) {
                        UnpackEditableAtom(token, selectEditableRange: false);
                    } else {
                        SelectionStart = token.Start;
                        SelectionEnd = token.End;
                    }
                } else if (!delete && extend) SelectionEnd = target;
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
            if (HitTestAtom(e.GetPosition(Presenter)) is { } token) {
                Focus();
                if (token.IsEditable && !IsReadOnly) {
                    UnpackEditableAtom(token, selectEditableRange: true);
                } else {
                    SelectionStart = token.Start;
                    SelectionEnd = token.End;
                }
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

    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        if (Presenter == null || Map.Atoms.Count == 0) return;
        var hit = HitTestAtom(e.GetPosition(Presenter));
        if (hit == _hoveredAtom) return;
        if (!_hasDefaultTip) {
            _defaultTip = ToolTip.GetTip(this);
            _hasDefaultTip = true;
        }
        _hoveredAtom = hit;
        if (hit is { } atom) {
            string raw = Map.Source.Substring(atom.Start, atom.Length);
            string tip = atom.Description ?? (atom.IsEditable
                ? $"{atom.Label} ({raw}) · 双击可编辑"
                : $"{atom.Label} ({raw})");
            ToolTip.SetTip(this, tip);
        } else {
            ToolTip.SetTip(this, _defaultTip);
        }
    }

    protected override void OnPointerExited(PointerEventArgs e) {
        base.OnPointerExited(e);
        if (_hoveredAtom != null) {
            _hoveredAtom = null;
            if (_hasDefaultTip) ToolTip.SetTip(this, _defaultTip);
        }
    }

    Atom? HitTestAtom(Point point) {
        if (Presenter == null || Map.Atoms.Count == 0) return null;
        var layout = Presenter.TextLayout;
        var hit = layout.HitTestPoint(point);
        if (Map.At(hit.CharacterHit.FirstCharacterIndex) is { } token &&
            layout.HitTestTextRange(token.Start, token.Length).Any(r => r.Contains(point)))
            return token;
        return null;
    }

    internal DataTransfer TransferSelection() {
        int start = Math.Min(SelectionStart, SelectionEnd), end = Math.Max(SelectionStart, SelectionEnd);
        var item = new DataTransferItem();
        item.Set(DataFormat.Text, Map.Display(start, end, a =>
            a.PreserveRawOnCopy ? Map.Source.Substring(a.Start, a.Length) : $"{{{a.Label}}}"));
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
