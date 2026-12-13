using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.CorePlugin.Sources.Files;

namespace Desuwa.CorePlugin.Elements.Folder;

internal sealed partial class FolderView {
    readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    string? _current, _anchor, _pressed, _dropTarget, _renaming;
    PointerPressedEventArgs? _press;
    Point _origin;
    bool _reduceOnClick;
    HashSet<string>? _beforeBox;
    readonly Border _marquee = new() {
        BorderBrush = Brushes.DodgerBlue, BorderThickness = new Thickness(1),
        Background = new SolidColorBrush(Color.FromArgb(48, 30, 144, 255)),
        IsHitTestVisible = false, ZIndex = 2
    };
    TextBox? _rename;

    void AttachInput() {
        _canvas.PointerPressed += Press;
        _canvas.PointerMoved += MovePointer;
        _canvas.PointerReleased += Release;
        _canvas.PointerCaptureLost += (_, e) => {
            if (_press?.Pointer == e.Pointer)
                StopPointer();
        };
        AddHandler(PointerWheelChangedEvent, Wheel, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
        GotFocus += (_, _) => UpdateSelection();
        LostFocus += (_, _) => UpdateSelection();
        AttachDrop();
    }

    void CancelInput() {
        StopPointer();
        EndRename(false);
        ClearDrop();
    }

    void StopPointer() {
        var pointer = _press?.Pointer;
        _press = null;
        _pressed = null;
        _beforeBox = null;
        _reduceOnClick = false;
        if (_marquee.Parent != null)
            _canvas.Children.Remove(_marquee);
        if (pointer?.Captured == _canvas)
            pointer.Capture(null);
    }

    int Hit(Point p) {
        // Leave a small gutter so a desktop filled with icons still permits box selection.
        var inset = _model.Mode == FolderViewMode.Desktop ? 4 : 1;
        foreach (var index in _visible.Keys) {
            if (_layout.Bounds(index).Deflate(inset).Contains(p))
                return index;
        }
        return -1;
    }

    void SetState(int index, FolderCell cell) {
        var key = _items[index];
        cell.SetState(_selected.Contains(key), IsFocused && _current == key, _dropTarget == key);
    }

    void UpdateSelection() {
        foreach (var (index, cell) in _visible)
            SetState(index, cell);
    }

    void Select(int index, KeyModifiers modifiers) {
        bool control = modifiers.HasFlag(KeyModifiers.Control);
        int anchor = _items.IndexOf(_anchor);
        if (!control)
            _selected.Clear();
        _current = index < 0 ? null : _items[index];
        if (index >= 0 && modifiers.HasFlag(KeyModifiers.Shift) && anchor >= 0) {
            for (int i = Math.Min(anchor, index); i <= Math.Max(anchor, index); i++)
                _selected.Add(_items[i]);
        } else if (_current != null) {
            _anchor = _current;
            if (!_selected.Add(_current) && control)
                _selected.Remove(_current);
        } else if (!control) {
            _anchor = null;
        }
        UpdateSelection();
    }

    void Press(object? sender, PointerPressedEventArgs e) {
        if (!_mounted || _press != null || (_rename != null && e.Source is Visual visual &&
                (visual == _rename || _rename.IsVisualAncestorOf(visual))))
            return;
        var button = e.GetCurrentPoint(_canvas).Properties.PointerUpdateKind;
        if (button is not (PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.RightButtonPressed))
            return;
        e.Handled = true;
        Focus();
        _origin = e.GetPosition(_canvas);
        int index = Hit(_origin);
        var key = index < 0 ? null : _items[index];
        bool selected = key != null && _selected.Contains(key);
        if (button == PointerUpdateKind.RightButtonPressed) {
            if (!selected)
                Select(index, KeyModifiers.None);
            return;
        }
        if (index >= 0 && e.ClickCount == 2 && _current == key && e.KeyModifiers == KeyModifiers.None) {
            Open(index);
            return;
        }
        if (selected && e.KeyModifiers == KeyModifiers.None) {
            _current = key;
            _reduceOnClick = true;
            UpdateSelection();
        } else {
            Select(index, e.KeyModifiers);
        }
        _pressed = key;
        _press = e;
        e.Pointer.Capture(_canvas);
        if (e.Pointer.Captured != _canvas)
            StopPointer();
    }

    void MovePointer(object? sender, PointerEventArgs e) {
        if (_press is not { } press || e.Pointer != press.Pointer)
            return;
        var point = e.GetPosition(_canvas);
        if (_beforeBox == null && Point.Distance(point, _origin) < 4)
            return;
        e.Handled = true;
        if (_pressed is { } key) {
            StopPointer();
            if (_selected.Contains(key))
                BeginFileDrag(press);
            return;
        }
        if (_beforeBox == null) {
            _beforeBox = new HashSet<string>(_selected, StringComparer.Ordinal);
            _canvas.Children.Add(_marquee);
        }
        var box = new Rect(_origin, point).Normalize().Intersect(new Rect(_layout.Extent));
        Canvas.SetLeft(_marquee, box.X);
        Canvas.SetTop(_marquee, box.Y);
        _marquee.Width = box.Width;
        _marquee.Height = box.Height;
        _selected.Clear();
        _selected.UnionWith(_beforeBox);
        _layout.Query(box, _query);
        foreach (int i in _query) {
            if (_layout.Bounds(i).Deflate(4).Intersects(box) && !_selected.Add(_items[i]))
                _selected.Remove(_items[i]);
        }
        _anchor = _current = _selected.FirstOrDefault();
        UpdateSelection();
    }

    void Release(object? sender, PointerReleasedEventArgs e) {
        if (e.InitialPressMouseButton == MouseButton.Right && _rename == null) {
            e.Handled = true;
            ShowMenu(e.GetPosition(_canvas));
        } else if (_press?.Pointer == e.Pointer && e.InitialPressMouseButton == MouseButton.Left) {
            if (_reduceOnClick)
                Select(_items.IndexOf(_pressed), KeyModifiers.None);
            StopPointer();
            e.Handled = true;
        }
    }

    void Wheel(object? sender, PointerWheelEventArgs e) {
        if (e.Delta.Y == 0 || !_mounted)
            return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) {
            int step = Math.Sign(e.Delta.Y);
            if (_model.Mode == FolderViewMode.Desktop) {
                _model.IconSize = Math.Clamp(_model.IconSize + step * 8, 16, 256);
            } else {
                _model.Mode = (FolderViewMode)Math.Clamp((int)_model.Mode - step,
                    (int)FolderViewMode.ExtraLargeIcons, (int)FolderViewMode.Content);
            }
            e.Handled = true;
        } else if (_layout.VerticalFlow && _scroll.Extent.Width > _scroll.Viewport.Width &&
                   _scroll.Extent.Height <= _scroll.Viewport.Height + 1) {
            _scroll.Offset = new Vector(_scroll.Offset.X - e.Delta.Y * _layout.Cell.Width, _scroll.Offset.Y);
            e.Handled = true;
        }
    }

    void Reveal(int index) {
        var rect = _layout.Bounds(index);
        var offset = _scroll.Offset;
        static double Show(double value, double extent, double start, double end) =>
            start < value ? start : end > value + extent ? Math.Min(start, end - extent) : value;
        _scroll.Offset = new Vector(Show(offset.X, Viewport.Width, rect.Left, rect.Right),
            Show(offset.Y, Viewport.Height, rect.Top, rect.Bottom));
    }

    void KeyPressed(object? sender, KeyEventArgs e) {
        if (!_mounted || _rename != null || !IsFocused)
            return;
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        int index = _items.IndexOf(_current);
        switch (e.Key) {
            case Key.A when control:
                for (int i = 0; i < _items.Count; i++)
                    _selected.Add(_items[i]);
                _current ??= _selected.FirstOrDefault();
                UpdateSelection();
                break;
            case Key.C or Key.X when control && _selected.Count > 0:
            case Key.V when control:
            case Key.Delete when _selected.Count > 0:
                if (!OperatingSystem.IsWindows() || TopLevel.GetTopLevel(this) is not { } owner)
                    return;
                try {
                    if (e.Key == Key.V)
                        ShellFiles.Paste(owner, _model.Path);
                    else if (e.Key == Key.Delete)
                        ShellFiles.Delete(owner, _items.Paths(_selected));
                    else
                        ShellFiles.Copy(_items.Paths(_selected), e.Key == Key.X);
                } catch (Exception ex) when (FileError(ex)) {
                    Error(ex.Message);
                }
                break;
            case Key.F2:
                BeginRename();
                break;
            case Key.F5:
                _feed?.Refresh();
                break;
            case Key.Enter when index >= 0:
                Open(index);
                break;
            case Key.Space when index >= 0:
                Select(index, e.KeyModifiers);
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End when _items.Count > 0:
                int next = _layout.Neighbor(index, e.Key);
                if (control && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) {
                    _current = _items[next];
                    UpdateSelection();
                } else {
                    Select(next, e.KeyModifiers);
                }
                Reveal(next);
                break;
            case Key.Escape:
                StopPointer();
                Select(-1, KeyModifiers.None);
                break;
            case Key.Apps:
            case Key.F10 when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                ShowMenu(index < 0 ? new Point(_scroll.Offset.X, _scroll.Offset.Y) : _layout.Bounds(index).Center);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    void ShowMenu(Point position) {
        if (!OperatingSystem.IsWindows() || TopLevel.GetTopLevel(this) is not { } owner)
            return;
        try {
            ShellMenu.Show(owner, _model.Path, _items.Paths(_selected), _canvas.PointToScreen(position), BeginRename);
        } catch (Exception ex) when (FileError(ex)) {
            Error(ex.Message);
        }
    }

    void BeginRename() {
        if (!_mounted || _selected.Count != 1 || _rename != null)
            return;
        _renaming = _selected.First();
        var index = _items.IndexOf(_renaming);
        var file = _items.Entry(index);
        Reveal(index);
        _rename = new TextBox { Text = file.Name, ZIndex = 3, Padding = new Thickness(4, 2) };
        _rename.KeyDown += (_, e) => {
            if (e.Key is Key.Enter or Key.Escape) {
                e.Handled = true;
                EndRename(e.Key == Key.Enter);
                Focus();
            }
        };
        _rename.LostFocus += (_, _) => EndRename(true);
        _canvas.Children.Add(_rename);
        PositionRename();
        _rename.Focus();
        _rename.SelectionStart = 0;
        _rename.SelectionEnd = file.IsDirectory ? file.Name.Length : Path.GetFileNameWithoutExtension(file.Name).Length;
    }

    void PositionRename() {
        int index = _items.IndexOf(_renaming);
        if (_rename == null || index < 0)
            return;
        var bounds = _layout.Bounds(index);
        _rename.Width = Math.Min(Viewport.Width, Math.Clamp(bounds.Width, 148, 300));
        Canvas.SetLeft(_rename, Math.Clamp(bounds.X, 0, Math.Max(0, _canvas.Width - _rename.Width)));
        Canvas.SetTop(_rename, bounds.Y + Math.Max(0, bounds.Height - 40));
    }

    void EndRename(bool commit) {
        if (_rename == null)
            return;
        var editor = _rename;
        var index = _items.IndexOf(_renaming);
        _rename = null;
        _renaming = null;
        _canvas.Children.Remove(editor);
        if (!commit || index < 0 || !OperatingSystem.IsWindows() || TopLevel.GetTopLevel(this) is not { } owner)
            return;
        var file = _items.Entry(index);
        try {
            if (editor.Text is { Length: > 0 } name && name != file.Name)
                ShellFiles.Rename(owner, file.Path, name);
        } catch (Exception ex) when (FileError(ex)) {
            Error(ex.Message);
        }
    }

    static bool FileError(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidOperationException
        or ArgumentException or COMException or Win32Exception or NotSupportedException;

    void Open(int index) {
        try {
            if (OperatingSystem.IsWindows())
                ShellFiles.Open(_items.Entry(index).Path);
        } catch (Exception ex) when (FileError(ex)) {
            Error(ex.Message);
        }
    }
}
