using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements.Shape;

public enum ShapeKind {
    Rectangle,
    Ellipse,
    Polygon,
    Star,
    Line,
    Arc,
    CustomPath
}

public sealed partial class ShapeElement : Element {
    internal const double MinStrokeThickness = 0;
    internal const double MaxStrokeThickness = 64;
    internal const double MinCornerRadius = 0;
    internal const double MaxCornerRadius = 512;
    internal const int MinSides = 3;
    internal const int MaxSides = 24;
    internal const double MinInnerRadiusRatio = 0.1;
    internal const double MaxInnerRadiusRatio = 0.95;
    internal const double MinAngle = -360;
    internal const double MaxAngle = 360;
    internal const double MinLineAngle = 0;
    internal const double MaxLineAngle = 360;
    internal const double MinDashLength = 0.5;
    internal const double MaxDashLength = 256;
    internal const double MinDashGap = 0;
    internal const double MaxDashGap = 256;

    [ObservableProperty] public partial ShapeKind Kind { get; set; } = ShapeKind.Rectangle;
    [ObservableProperty] public partial BrushSpec? Fill { get; set; } = new SolidSpec(Color.FromArgb(64, 255, 255, 255));
    [ObservableProperty] public partial BrushSpec? Stroke { get; set; }
    [ObservableProperty] public partial double StrokeThickness { get; set; } = 0;
    [ObservableProperty] public partial double CornerRadius { get; set; } = 16;
    [ObservableProperty] public partial int Sides { get; set; } = 6;
    [ObservableProperty] public partial double InnerRadiusRatio { get; set; } = 0.45;
    [ObservableProperty] public partial double StartAngle { get; set; } = -90;
    [ObservableProperty] public partial double SweepAngle { get; set; } = 270;
    [ObservableProperty] public partial double LineAngle { get; set; } = 0;
    [ObservableProperty] public partial bool Dashed { get; set; } = false;
    [ObservableProperty] public partial double DashLength { get; set; } = 8;
    [ObservableProperty] public partial double DashGap { get; set; } = 6;
    [ObservableProperty] public partial string PathData { get; set; } = string.Empty;
    [ObservableProperty] public partial Stretch PathStretch { get; set; } = Stretch.Uniform;

    internal static ShapeElement CreateDefault() => new() {
        Kind = ShapeKind.Rectangle,
        Fill = new SolidSpec(Color.FromArgb(64, 255, 255, 255)),
        Stroke = new SolidSpec(Color.FromArgb(140, 255, 255, 255)),
        StrokeThickness = 1.5,
        CornerRadius = 16
    };
}

internal static class ShapeState {
    internal static void Write(ShapeElement shape, JsonObject data) {
        data["kind"] = shape.Kind switch {
            ShapeKind.Rectangle => "rectangle",
            ShapeKind.Ellipse => "ellipse",
            ShapeKind.Polygon => "polygon",
            ShapeKind.Star => "star",
            ShapeKind.Line => "line",
            ShapeKind.Arc => "arc",
            ShapeKind.CustomPath => "customPath",
            _ => throw new JsonException("Invalid shape kind.")
        };
        if (shape.Fill is { } fill)
            data["fill"] = BrushState.Write(fill);
        else
            data.Remove("fill");

        if (shape.Stroke is { } stroke)
            data["stroke"] = BrushState.Write(stroke);
        else
            data.Remove("stroke");

        data["strokeThickness"] = ValidateRange(shape.StrokeThickness, "strokeThickness", ShapeElement.MinStrokeThickness, ShapeElement.MaxStrokeThickness);
        data["cornerRadius"] = ValidateRange(shape.CornerRadius, "cornerRadius", ShapeElement.MinCornerRadius, ShapeElement.MaxCornerRadius);
        data["sides"] = ValidateIntRange(shape.Sides, "sides", ShapeElement.MinSides, ShapeElement.MaxSides);
        data["innerRadiusRatio"] = ValidateRange(shape.InnerRadiusRatio, "innerRadiusRatio", ShapeElement.MinInnerRadiusRatio, ShapeElement.MaxInnerRadiusRatio);
        data["startAngle"] = ValidateRange(shape.StartAngle, "startAngle", ShapeElement.MinAngle, ShapeElement.MaxAngle);
        data["sweepAngle"] = ValidateRange(shape.SweepAngle, "sweepAngle", ShapeElement.MinAngle, ShapeElement.MaxAngle);
        data["lineAngle"] = ValidateRange(shape.LineAngle, "lineAngle", ShapeElement.MinLineAngle, ShapeElement.MaxLineAngle);
        data["dashed"] = shape.Dashed;
        data["dashLength"] = ValidateRange(shape.DashLength, "dashLength", ShapeElement.MinDashLength, ShapeElement.MaxDashLength);
        data["dashGap"] = ValidateRange(shape.DashGap, "dashGap", ShapeElement.MinDashGap, ShapeElement.MaxDashGap);
        data["pathData"] = shape.PathData ?? string.Empty;
        data["pathStretch"] = shape.PathStretch switch {
            Stretch.None => "none",
            Stretch.Fill => "fill",
            Stretch.Uniform => "uniform",
            Stretch.UniformToFill => "uniformToFill",
            _ => throw new JsonException("Invalid shape pathStretch.")
        };
    }

    internal static void Read(ShapeElement shape, JsonObject data) {
        var kind = CorePlugin.Required<string>(data, "kind") switch {
            "rectangle" => ShapeKind.Rectangle,
            "ellipse" => ShapeKind.Ellipse,
            "polygon" => ShapeKind.Polygon,
            "star" => ShapeKind.Star,
            "line" => ShapeKind.Line,
            "arc" => ShapeKind.Arc,
            "customPath" => ShapeKind.CustomPath,
            _ => throw new JsonException("Invalid shape kind.")
        };
        var fill = data.TryGetPropertyValue("fill", out var fillNode) ? BrushState.Read(fillNode) : null;
        var stroke = data.TryGetPropertyValue("stroke", out var strokeNode) ? BrushState.Read(strokeNode) : null;
        var strokeThickness = ValidateRange(CorePlugin.Required<double>(data, "strokeThickness"), "strokeThickness", ShapeElement.MinStrokeThickness, ShapeElement.MaxStrokeThickness);
        var cornerRadius = ValidateRange(CorePlugin.Required<double>(data, "cornerRadius"), "cornerRadius", ShapeElement.MinCornerRadius, ShapeElement.MaxCornerRadius);
        var sides = ValidateIntRange(CorePlugin.Required<int>(data, "sides"), "sides", ShapeElement.MinSides, ShapeElement.MaxSides);
        var innerRadiusRatio = ValidateRange(CorePlugin.Required<double>(data, "innerRadiusRatio"), "innerRadiusRatio", ShapeElement.MinInnerRadiusRatio, ShapeElement.MaxInnerRadiusRatio);
        var startAngle = ValidateRange(CorePlugin.Required<double>(data, "startAngle"), "startAngle", ShapeElement.MinAngle, ShapeElement.MaxAngle);
        var sweepAngle = ValidateRange(CorePlugin.Required<double>(data, "sweepAngle"), "sweepAngle", ShapeElement.MinAngle, ShapeElement.MaxAngle);
        var lineAngle = ValidateRange(CorePlugin.Required<double>(data, "lineAngle"), "lineAngle", ShapeElement.MinLineAngle, ShapeElement.MaxLineAngle);
        var dashed = CorePlugin.Required<bool>(data, "dashed");
        var dashLength = ValidateRange(CorePlugin.Required<double>(data, "dashLength"), "dashLength", ShapeElement.MinDashLength, ShapeElement.MaxDashLength);
        var dashGap = ValidateRange(CorePlugin.Required<double>(data, "dashGap"), "dashGap", ShapeElement.MinDashGap, ShapeElement.MaxDashGap);
        var pathData = CorePlugin.Required<string>(data, "pathData");
        var pathStretch = CorePlugin.Required<string>(data, "pathStretch") switch {
            "none" => Stretch.None,
            "fill" => Stretch.Fill,
            "uniform" => Stretch.Uniform,
            "uniformToFill" => Stretch.UniformToFill,
            _ => throw new JsonException("Invalid shape pathStretch.")
        };

        shape.Kind = kind;
        shape.Fill = fill;
        shape.Stroke = stroke;
        shape.StrokeThickness = strokeThickness;
        shape.CornerRadius = cornerRadius;
        shape.Sides = sides;
        shape.InnerRadiusRatio = innerRadiusRatio;
        shape.StartAngle = startAngle;
        shape.SweepAngle = sweepAngle;
        shape.LineAngle = lineAngle;
        shape.Dashed = dashed;
        shape.DashLength = dashLength;
        shape.DashGap = dashGap;
        shape.PathData = pathData;
        shape.PathStretch = pathStretch;
    }

    static double ValidateRange(double value, string field, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max
            ? value
            : throw new JsonException($"Expected '{field}' between {min} and {max}.");

    static int ValidateIntRange(int value, string field, int min, int max) =>
        value >= min && value <= max
            ? value
            : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}
