using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Assets;

namespace Desuwa.CorePlugin.Paint;

// Geometry is relative to the painted rectangle, not the enclosing element.
public abstract record BrushSpec {
    public double Opacity { get; init; } = 1;

    public static ImmutableArray<ColorStop> MoveStop(ImmutableArray<ColorStop> stops, int index,
        double offset, out int newIndex) {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)stops.Length);
        if (offset is not (>= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(offset));
        newIndex = index;
        if (offset == stops[index].Offset)
            return stops;
        var result = stops.ToBuilder();
        while (newIndex > 0 && offset < stops[newIndex - 1].Offset) {
            result[newIndex] = stops[newIndex - 1];
            newIndex--;
        }
        while (newIndex + 1 < stops.Length && offset > stops[newIndex + 1].Offset) {
            result[newIndex] = stops[newIndex + 1];
            newIndex++;
        }
        result[newIndex] = stops[index] with { Offset = offset };
        return result.MoveToImmutable();
    }
}

public sealed record SolidSpec(Color Color) : BrushSpec;
public readonly record struct ColorStop(double Offset, Color Color, Guid Key) {
    public ColorStop(double Offset, Color Color) : this(Offset, Color, Guid.NewGuid()) { }
}
public abstract record GradientSpec(ImmutableArray<ColorStop> Stops) : BrushSpec;
public sealed record LinearSpec(ImmutableArray<ColorStop> Stops, Point Start, Point End) : GradientSpec(Stops);
public sealed record RadialSpec(ImmutableArray<ColorStop> Stops, Point Center, Point Origin,
    double RadiusX, double RadiusY) : GradientSpec(Stops);
public sealed record ImageSpec(ResourceReference? Source, Stretch Stretch = Stretch.UniformToFill,
    AlignmentX AlignmentX = AlignmentX.Center, AlignmentY AlignmentY = AlignmentY.Center,
    double Zoom = 1, double OffsetX = 0, double OffsetY = 0) : BrushSpec;
public sealed record AcrylicSpec(Color Tint, double TintOpacity, double MaterialOpacity, Color Fallback) : BrushSpec;
