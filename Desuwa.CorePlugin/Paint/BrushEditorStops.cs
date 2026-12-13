using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Desuwa.CorePlugin.Paint;

internal sealed class BrushEditorStops : Control {
    const double Inset = 12;
    static readonly Pen Edge = new(Brushes.Black, 1);
    static readonly Pen Ring = new(Brushes.White, 2);
    readonly BrushEditor _editor;
    readonly LinearGradientBrush _strip = new() {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative)
    };
    readonly List<SolidColorBrush> _colors = [];
    ImmutableArray<ColorStop> _stops;
    IPointer? _pointer;
    GradientSpec? _beforeDrag, _lastDrag;
    int _selected, _initialIndex, _lastIndex;
    double _grabOffset;

    internal BrushEditorStops(BrushEditor editor) {
        _editor = editor;
        Focusable = true;
        AutomationProperties.SetName(this, "渐变色标");
    }

    // Geometry and opacity edits don't affect the strip. Only changes to the index
    // or count require updating the navigation controls.
    internal bool Refresh(ImmutableArray<ColorStop> stops, int index) {
        if (_stops == stops && _selected == index) return false;
        bool navigationChanged = _selected != index || _stops.IsDefault || _stops.Length != stops.Length;
        _selected = index;
        if (_stops != stops) {
            _stops = stops;
            var ramp = _strip.GradientStops;
            while (ramp.Count > stops.Length)
                ramp.RemoveAt(ramp.Count - 1);
            for (int i = 0; i < stops.Length; i++) {
                if (i == ramp.Count) ramp.Add(new GradientStop());
                if (i == _colors.Count) _colors.Add(new SolidColorBrush());
                ramp[i].Offset = stops[i].Offset;
                ramp[i].Color = _colors[i].Color = stops[i].Color;
            }
        }
        InvalidateVisual();
        return navigationChanged;
    }

    double TrackWidth => Math.Max(1, Bounds.Width - 2 * Inset);
    double X(int index) => Inset + _stops[index].Offset * TrackWidth;
    double Offset(double x) => Math.Clamp((x - Inset) / TrackWidth, 0, 1);

    public override void Render(DrawingContext context) {
        if (_stops.IsDefaultOrEmpty) return;
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        double y = Bounds.Height / 2;
        var track = new Rect(Inset, y - 9, TrackWidth, 18);
        context.FillRectangle(BrushEditor.Checker, track, 4);
        context.FillRectangle(_strip, track, 4);
        for (int i = 0; i < _stops.Length; i++) {
            if (i != _selected) DrawHandle(i, 6);
        }
        DrawHandle(_selected, 9);

        void DrawHandle(int index, double radius) {
            var center = new Point(X(index), y);
            context.DrawEllipse(BrushEditor.Checker, Edge, center, radius + 1.5, radius + 1.5);
            context.DrawEllipse(_colors[index], Ring, center, radius, radius);
            context.DrawEllipse(null, Edge, center, radius - 1, radius - 1);
        }
    }

    internal void Add() {
        if (_editor.Value is not GradientSpec gradient || gradient.Stops.Length >= 64) return;
        // Split the widest interval, including unoccupied space at either end.
        double start = 0, widest = 0, offset = 0;
        for (int i = 0; i <= gradient.Stops.Length; i++) {
            double end = i == gradient.Stops.Length ? 1 : gradient.Stops[i].Offset;
            if (end - start > widest) {
                widest = end - start;
                offset = (start + end) / 2;
            }
            start = end;
        }
        Insert(gradient, offset);
    }

    void Insert(GradientSpec gradient, double offset) {
        var stops = gradient.Stops;
        int i = 0;
        while (i < stops.Length && stops[i].Offset <= offset) i++;
        var color = i == 0 ? stops[0].Color : i == stops.Length ? stops[^1].Color : Between(stops[i - 1], stops[i], offset);
        _editor.Value = gradient with { Stops = stops.Insert(i, new ColorStop(offset, color)) };
        _editor.SelectedStop = i;
    }

    static Color Between(ColorStop left, ColorStop right, double offset) {
        var t = (offset - left.Offset) / (right.Offset - left.Offset);
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
        var a = left.Color;
        var b = right.Color;
        return Color.FromArgb(Mix(a.A, b.A), Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B));
    }

    internal void Remove() {
        if (_editor.Value is GradientSpec gradient && gradient.Stops.Length > 2)
            _editor.Value = gradient with { Stops = gradient.Stops.RemoveAt(_editor.SelectedStop) };
    }

    internal void Reverse() {
        if (_editor.Value is not GradientSpec gradient) return;
        var stops = gradient.Stops;
        var reversed = ImmutableArray.CreateBuilder<ColorStop>(stops.Length);
        for (int i = stops.Length - 1; i >= 0; i--)
            reversed.Add(stops[i] with { Offset = 1 - stops[i].Offset });
        _editor.Value = gradient with { Stops = reversed.MoveToImmutable() };
        _editor.SelectedStop = stops.Length - 1 - _editor.SelectedStop;
    }

    internal void Move(double offset) {
        if (_editor.Value is not GradientSpec gradient || gradient.Stops[_editor.SelectedStop].Offset == offset) return;
        var stops = BrushSpec.MoveStop(gradient.Stops, _editor.SelectedStop, offset, out var index);
        _editor.Value = gradient with { Stops = stops };
        _editor.SelectedStop = index;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e) {
        base.OnPointerPressed(e);
        if (_pointer != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        if (_editor.Value is not GradientSpec gradient) return;
        double x = e.GetPosition(this).X;
        int nearest = _editor.SelectedStop;
        double distance = Math.Abs(x - X(nearest));
        for (int i = 0; i < _stops.Length; i++) {
            double d = Math.Abs(x - X(i));
            if (d < distance) {
                nearest = i;
                distance = d;
            }
        }
        _beforeDrag = gradient;
        _initialIndex = _editor.SelectedStop;
        if (distance > 10 && _stops.Length < 64)
            Insert(gradient, Offset(x));
        else
            _editor.SelectedStop = nearest;
        _lastDrag = _editor.Value as GradientSpec;
        _lastIndex = _editor.SelectedStop;
        _grabOffset = x - X(_lastIndex);
        _pointer = e.Pointer;
        _pointer.Capture(this);
        if (e.Pointer.Captured != this) EndDrag();
        e.Handled = true;
    }

    // A binding update or a canvas edit supersedes this gesture, including its undo snapshot.
    bool IsCurrent => ReferenceEquals(_editor.Value, _lastDrag) && _editor.SelectedStop == _lastIndex;

    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        if (e.Pointer != _pointer) return;
        if (!IsCurrent) {
            EndDrag();
            return;
        }
        Move(Offset(e.GetPosition(this).X - _grabOffset));
        _lastDrag = _editor.Value as GradientSpec;
        _lastIndex = _editor.SelectedStop;
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        if (e.Pointer != _pointer || e.InitialPressMouseButton != MouseButton.Left) return;
        EndDrag();
        e.Handled = true;
    }

    internal bool CancelDrag() {
        if (_pointer == null) return false;
        var original = _beforeDrag;
        bool restore = IsCurrent;
        EndDrag();
        if (restore) {
            _editor.Value = original;
            _editor.SelectedStop = _initialIndex;
        }
        return true;
    }

    void EndDrag() {
        var pointer = _pointer;
        _pointer = null;
        _beforeDrag = _lastDrag = null;
        if (pointer?.Captured == this) pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) {
        base.OnPointerCaptureLost(e);
        if (e.Pointer == _pointer && e.Pointer.Captured != this) EndDrag();
    }
}
