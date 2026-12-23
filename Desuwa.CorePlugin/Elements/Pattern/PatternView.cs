using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Pattern;

// A single vector tile, independent of canvas size. No per-dot controls, timers or shader service.
public sealed class PatternView : Control, IElementView<PatternElement> {
    PatternElement? _element;
    IDriverValues? _drivers;
    DrawingBrush? _tile;
    internal double? PreviewPitch {
        get;
        set {
            if (field == value)
                return;
            field = value;
            Rebuild();
        }
    }

    public void Mount(PatternElement element, ElementContext context) {
        _element = element;
        _drivers = context.BindDrivers(OnDriversUpdated);
        element.PropertyChanged += OnChanged;
        Rebuild();
    }

    public void Unmount() {
        if (_element != null)
            _element.PropertyChanged -= OnChanged;
        _element = null;
        _drivers = null;
        PreviewPitch = null;
        _tile = null;
    }

    void OnDriversUpdated(IDriverValues values) {
        _drivers = values;
        Rebuild();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(PatternElement.Pitch) or nameof(PatternElement.WeightPercent)
            or nameof(PatternElement.Kind) or nameof(PatternElement.Color) or nameof(PatternElement.MotifAngle))
            Rebuild();
    }

    void Rebuild() {
        if (_element == null)
            return;

        var pitch = PreviewPitch ?? Math.Clamp(
            _drivers?.Get(PatternElement.PitchField, _element.Pitch) ?? _element.Pitch,
            PatternElement.MinPitch, PatternElement.MaxPitch);
        var weightPercent = Math.Clamp(
            _drivers?.Get(PatternElement.WeightPercentField, _element.WeightPercent) ?? _element.WeightPercent,
            PatternElement.MinWeight, PatternElement.MaxWeight);
        var weight = pitch * weightPercent / 100;
        var bounds = new Rect(0, 0, pitch, pitch);
        var angle = _element.Kind == PatternKind.Dots ? 0 : Math.Clamp(
            _drivers?.Get(PatternElement.MotifAngleField, _element.MotifAngle) ?? _element.MotifAngle,
            -PatternElement.MaxMotifAngle, PatternElement.MaxMotifAngle);
        var color = _drivers?.Get(PatternElement.ColorField, _element.Color) ?? _element.Color;
        var drawing = new DrawingGroup {
            Children = {
                // The transparent margin participates in the tile bounds.
                new GeometryDrawing { Geometry = new RectangleGeometry(bounds), Brush = Brushes.Transparent },
                new GeometryDrawing {
                    Geometry = TileMark(_element.Kind, bounds, weight, angle),
                    Brush = new SolidColorBrush(color)
                }
            }
        };
        _tile = new DrawingBrush(drawing) {
            TileMode = TileMode.Tile,
            Stretch = Stretch.Fill,
            // Sample the same cell even when the rotated geometry spills outside it.
            SourceRect = angle == 0 ? RelativeRect.Fill : new RelativeRect(bounds, RelativeUnit.Absolute),
            DestinationRect = new RelativeRect(bounds, RelativeUnit.Absolute)
        };
        InvalidateVisual();
    }

    static Geometry TileMark(PatternKind kind, Rect tile, double weight, double angle) {
        var pitch = tile.Width;
        var mark = Mark(kind, pitch, weight, mergeArms: angle != 0);
        if (angle == 0)
            return mark;

        var rotation = new RotateTransform(angle, tile.Center.X, tile.Center.Y);
        mark.Transform = rotation;
        var extent = mark.Bounds;
        if (tile.Contains(extent))
            return mark;

        // Include spill from adjacent cells so marks crossing a tile edge remain intact.
        // Fill the combined path once so overlapping marks don't darken.
        var repeated = mark;
        for (int y = -1; y <= 1; y++) {
            for (int x = -1; x <= 1; x++) {
                var offset = new Vector(x * pitch, y * pitch);
                if ((x == 0 && y == 0) || !tile.Intersects(extent.Translate(offset)))
                    continue;
                var neighbor = Mark(kind, pitch, weight, mergeArms: true);
                neighbor.Transform = new MatrixTransform(rotation.Value * Matrix.CreateTranslation(offset));
                repeated = new CombinedGeometry(GeometryCombineMode.Union, repeated, neighbor);
            }
        }
        return repeated;
    }

    static Geometry Mark(PatternKind kind, double pitch, double weight, bool mergeArms) {
        var edge = (pitch - weight) / 2;
        if (kind == PatternKind.Dots)
            return new EllipseGeometry(new Rect(edge, edge, weight, weight));
        if (kind == PatternKind.Rules)
            return new RectangleGeometry(new Rect(0, edge, pitch, weight));

        var margin = kind == PatternKind.Crosses ? pitch / 5 : 0;
        var length = pitch - 2 * margin;
        var horizontal = new RectangleGeometry(new Rect(margin, edge, length, weight));
        var vertical = new RectangleGeometry(new Rect(edge, margin, weight, length));
        // Rotated paths share one outline, avoiding antialiased internal edges.
        return mergeArms
            ? new CombinedGeometry(GeometryCombineMode.Union, horizontal, vertical)
            : new GeometryGroup { FillRule = FillRule.NonZero, Children = { horizontal, vertical } };
    }

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsFinite(availableSize.Width) ? availableSize.Width : 240,
        double.IsFinite(availableSize.Height) ? availableSize.Height : 160);

    public override void Render(DrawingContext context) {
        if (_tile != null && Bounds.Width > 0 && Bounds.Height > 0)
            context.FillRectangle(_tile, new Rect(Bounds.Size));
    }
}
