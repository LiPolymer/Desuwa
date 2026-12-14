using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Pattern;

// A single vector tile, independent of canvas size. No per-dot controls, timers or shader service.
public sealed class PatternView : Control, IElementView<PatternElement> {
    PatternElement? _element;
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
        element.PropertyChanged += OnChanged;
        Rebuild();
    }

    public void Unmount() {
        if (_element != null)
            _element.PropertyChanged -= OnChanged;
        _element = null;
        PreviewPitch = null;
        _tile = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(PatternElement.Pitch) or nameof(PatternElement.WeightPercent)
            or nameof(PatternElement.Kind) or nameof(PatternElement.Color))
            Rebuild();
    }

    void Rebuild() {
        if (_element == null)
            return;

        var pitch = PreviewPitch ?? _element.Pitch;
        var weight = pitch * _element.WeightPercent / 100;
        var bounds = new Rect(0, 0, pitch, pitch);
        var drawing = new DrawingGroup {
            Children = {
                // The transparent margin participates in the tile bounds.
                new GeometryDrawing { Geometry = new RectangleGeometry(bounds), Brush = Brushes.Transparent },
                new GeometryDrawing {
                    Geometry = Mark(_element.Kind, pitch, weight),
                    Brush = new SolidColorBrush(_element.Color)
                }
            }
        };
        _tile = new DrawingBrush(drawing) {
            TileMode = TileMode.Tile,
            Stretch = Stretch.Fill,
            DestinationRect = new RelativeRect(bounds, RelativeUnit.Absolute)
        };
        InvalidateVisual();
    }

    static Geometry Mark(PatternKind kind, double pitch, double weight) {
        var edge = (pitch - weight) / 2;
        if (kind == PatternKind.Dots)
            return new EllipseGeometry(new Rect(edge, edge, weight, weight));
        if (kind == PatternKind.Rules)
            return new RectangleGeometry(new Rect(0, edge, pitch, weight));

        var margin = kind == PatternKind.Crosses ? pitch / 5 : 0;
        var length = pitch - 2 * margin;
        // Combine once so the intersection is no darker than either stroke.
        return new GeometryGroup {
            FillRule = FillRule.NonZero,
            Children = {
                new RectangleGeometry(new Rect(margin, edge, length, weight)),
                new RectangleGeometry(new Rect(edge, margin, weight, length))
            }
        };
    }

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsFinite(availableSize.Width) ? availableSize.Width : 240,
        double.IsFinite(availableSize.Height) ? availableSize.Height : 160);

    public override void Render(DrawingContext context) {
        if (_tile != null && Bounds.Width > 0 && Bounds.Height > 0)
            context.FillRectangle(_tile, new Rect(Bounds.Size));
    }
}
