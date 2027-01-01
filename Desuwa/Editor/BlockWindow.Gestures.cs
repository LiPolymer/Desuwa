using System;
using System.Linq;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Scene;

namespace Desuwa.Editor;

internal sealed partial class BlockWindow {
    IPointer? _pointer;
    Point _press;
    Vector _start, _grab;
    BlockId? _drag;
    bool _moving;
    readonly Border _ghost = new() { Padding = new Thickness(12, 6), CornerRadius = new CornerRadius(6), IsHitTestVisible = false,
        Background = Brushes.DimGray, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, Opacity = .92 };
    sealed record Drop(Element Parent, bool Child);
    sealed record Landing(Element? Parent, int Index, string? Error);

    Control Socket(Element parent, bool child) {
        var label = Label(child ? "＋   放入子组件" : "＋   放入修饰器");
        label.Opacity = .72;
        return new Border { Tag = new Drop(parent, child), Child = label, Padding = new Thickness(10, 5),
            Background = Brushes.Transparent, BorderBrush = Brushes.Gray, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(.5) };
    }

    void UpdateMatrix() {
        _matrix.Matrix = Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(_offset.X, _offset.Y);
        _percent.Text = $"{_zoom:P0}";
        _viewport.Children[0].InvalidateVisual();
        _cables.InvalidateVisual();
    }

    Point ToWorld(Point p) => new((p.X - _offset.X) / _zoom, (p.Y - _offset.Y) / _zoom);
    void Zoom(Point pivot, double factor) {
        var origin = ToWorld(pivot);
        _zoom = Math.Clamp(_zoom * factor, .15, 2.5);
        _offset = pivot - origin * _zoom;
        UpdateMatrix();
    }
    void Fit() {
        var rect = _cards.Values.Where(c => c.Parent == _world).Select(c => c.Bounds).Aggregate((a, b) => a.Union(b));
        _zoom = Math.Clamp(Math.Min((_viewport.Bounds.Width - 48) / rect.Width, (_viewport.Bounds.Height - 48) / rect.Height), .15, 1);
        _offset = new Vector(_viewport.Bounds.Width / 2 - rect.Center.X * _zoom, _viewport.Bounds.Height / 2 - rect.Center.Y * _zoom);
        UpdateMatrix();
    }

    void Press(object? sender, PointerPressedEventArgs e) {
        if (_pointer != null || e.Source is not Visual source) return;
        var props = e.GetCurrentPoint(_viewport).Properties;
        if (!props.IsLeftButtonPressed && !props.IsMiddleButtonPressed) return;
        if (props.IsLeftButtonPressed && source.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c.Tag is Jack) is { Tag: Jack jack }) {
            _pointer = e.Pointer;
            _cable = jack;
            _end = e.GetPosition(_viewport);
            e.Pointer.Capture(_viewport);
            e.Handled = true;
            return;
        }
        if (source.GetSelfAndVisualAncestors().Any(v => v is Button or TextBox)) return;
        var header = source.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c.Tag is BlockId);
        _drag = props.IsMiddleButtonPressed ? null : header?.Tag as BlockId?;
        _press = e.GetPosition(_viewport);
        _start = _offset;
        if (_drag is { } id) {
            var card = _cards[id];
            _grab = ToWorld(_press) - (card.TranslatePoint(default, _world) ?? default);
        }
        _viewport.Focus();
        _pointer = e.Pointer;
        e.Pointer.Capture(_viewport);
        e.Handled = true;
    }

    void Move(object? sender, PointerEventArgs e) {
        if (_pointer != e.Pointer) return;
        var p = e.GetPosition(_viewport);
        if (_cable != null) { PreviewCable(p); return; }
        if (!_moving && ((Vector)(p - _press)).Length < 4) return;
        _moving = true;
        if (_drag is not { } id) {
            _offset = _start + (p - _press);
            UpdateMatrix();
        } else {
            if (_ghost.Parent == null) {
                _ghost.Child = new TextBlock { Text = _nodes.TryGetValue(id, out var n) ? n.Name : NameOf(_blocks[id]), Foreground = Brushes.White };
                _viewport.Children.Add(_ghost);
            }
            _ghost.RenderTransform = new TranslateTransform(p.X + 12, p.Y + 10);
            var landing = Destination(id, p);
            _status.Text = landing.Error ?? (landing.Parent == null ? (_cards[id].Parent == _world ? "移动积木" : "松开以拆下，保留所有接线") : $"挂到 {landing.Parent.Name} · 第 {landing.Index + 1} 位");
        }
    }

    Landing Destination(BlockId id, Point point) {
        if (!new Rect(_viewport.Bounds.Size).Contains(point)) {
            _indicator.Clear();
            return new(null, 0, "已离开画布，松开取消");
        }
        var source = _blocks.GetValueOrDefault(id);
        if (source?.Removable != true && _cards[id].Parent != _world) return new(null, 0, "固定字段不能拆下");
        if (source?.Removable != true) {
            _indicator.Clear();
            return new(null, 0, null);
        }
        var cursor = ToWorld(point);
        // Child controls are added before their containing cards. Prefer the innermost matching card.
        var hit = _cards.FirstOrDefault(pair => pair.Value.TranslatePoint(default, _world) is { } origin && new Rect(origin, pair.Value.Bounds.Size).Contains(cursor));
        if (hit.Value == null || hit.Key == id && hit.Value.Parent == _world) {
            _indicator.Clear();
            return new(null, 0, source?.Removable == true ? _edits.Issue(source, null) : null);
        }
        var target = _blocks.GetValueOrDefault(hit.Key);
        Element? parent = target?.Model as Element;
        bool child = source?.Model is Element;
        string? error = null;
        var rect = new Rect(hit.Value.TranslatePoint(default, _viewport)!.Value, hit.Value.Bounds.Size * _zoom);
        var index = -1;
        var socket = hit.Value.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Tag is Drop &&
            b.TranslatePoint(default, _world) is { } pos && new Rect(pos, b.Bounds.Size).Contains(cursor));
        if (socket?.Tag is Drop drop) {
            parent = drop.Parent;
            if (drop.Child != child) error = "插槽类型不兼容";
            rect = new Rect(socket.TranslatePoint(default, _viewport)!.Value, socket.Bounds.Size * _zoom);
        } else if (target?.Removable == true && target.Parent != null && target.Slot == source?.Slot &&
                   (parent is not IContainer || point.Y < rect.Top + 12 * _zoom || point.Y >= rect.Bottom - 12 * _zoom)) {
            bool after = point.Y > rect.Center.Y;
            if (target.Model is Element { Parent: { } container } el) {
                parent = (Element)container;
                index = container.Children.IndexOf(el);
            } else if (target.Model is Modifier { Owner: { } owner } mod) {
                parent = owner;
                index = owner.Modifiers.IndexOf(mod);
            }
            if (after) index++;
            rect = new Rect(rect.X, after ? rect.Bottom : rect.Top, rect.Width, 0);
        }
        if (parent == null || source?.Removable != true) error ??= "请选择兼容的结构插槽";
        else error ??= _edits.Issue(source, parent);
        if (index < 0 && parent != null) index = child ? (parent as IContainer)?.Children.Count ?? 0 : parent.Modifiers.Count;
        if (parent != null && source?.Parent?.Owner == parent.Id) {
            int old = source.Model is Element el ? ((IContainer)parent).Children.IndexOf(el) : parent.Modifiers.IndexOf((Modifier)source.Model);
            if (old < index) index--;
        }
        var verdict = error == null ? DropVerdict.Allowed : DropVerdict.Rejected;
        if (rect.Height == 0) _indicator.Insert(rect.X, rect.Y, rect.Width, verdict);
        else _indicator.Receive(rect, verdict);
        return new(parent, index, error);
    }

    void Release(object? sender, PointerReleasedEventArgs e) {
        if (_pointer != e.Pointer) return;
        var point = e.GetPosition(_viewport);
        if (_cable != null) { DropCable(point); return; }
        var id = _drag;
        var moving = _moving;
        var landing = moving && id.HasValue ? Destination(id.Value, point) : null;
        Cancel();
        if (id is not { } key) return;
        if (!moving) {
            if (_blocks.TryGetValue(key, out var selected) && selected.Element is { } owner && _workspace.ActiveLayer.Contains(owner)) {
                _workspace.Select(owner, false);
                _inspector.FocusTarget(selected.Model);
            }
            Selected(key);
            return;
        }
        if (landing?.Error != null) { _status.Text = landing.Error; return; }
        var location = ToWorld(point) - _grab;
        var position = new BlockPosition(location.X, location.Y, Collapsed(key));
        if (landing!.Parent == null && _cards[key].Parent == _world)
            _edits.Edit(() => _edits.Position(key, position), _workspace.Selection);
        else Commit(() => _edits.Move(_blocks[key], landing.Parent, landing.Index, position));
    }

    void Cancel() {
        var pointer = _pointer;
        _pointer = null;
        if (_cable != null) { _cable = null; _cables.InvalidateVisual(); }
        _drag = null;
        _moving = false;
        _indicator.Clear();
        _viewport.Children.Remove(_ghost);
        if (pointer?.Captured == _viewport) pointer.Capture(null);
    }
    protected override void OnEscape() {
        if (_pointer != null) Cancel();
        else base.OnEscape();
    }
}
