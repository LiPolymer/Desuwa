using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Assets;
using static Desuwa.CorePlugin.CorePlugin;

namespace Desuwa.CorePlugin.Paint;

public static class BrushState {
    internal static void Write(BrushModel model, JsonObject data) {
        var brush = model.BaseValue;
        Validate(brush, model);
        if (brush == null) {
            data["kind"] = "none";
            return;
        }
        data["opacity"] = brush.Opacity;
        switch (brush) {
            case SolidSpec solid:
                data["kind"] = "solid";
                data["color"] = Hex(solid.Color);
                break;
            case LinearSpec linear:
                data["kind"] = "linear";
                data["start"] = PointData(linear.Start);
                data["end"] = PointData(linear.End);
                break;
            case RadialSpec radial:
                data["kind"] = "radial";
                data["center"] = PointData(radial.Center);
                data["origin"] = PointData(radial.Origin);
                data["radiusX"] = radial.RadiusX;
                data["radiusY"] = radial.RadiusY;
                break;
            case ImageSpec image:
                data["kind"] = "image";
                FileReference.Write(data, image.Source, "path");
                data["stretch"] = image.Stretch.ToString();
                data["alignmentX"] = image.AlignmentX.ToString();
                data["alignmentY"] = image.AlignmentY.ToString();
                data["zoom"] = image.Zoom;
                data["offsetX"] = image.OffsetX;
                data["offsetY"] = image.OffsetY;
                break;
            case AcrylicSpec acrylic:
                data["kind"] = "acrylic";
                data["tint"] = Hex(acrylic.Tint);
                data["tintOpacity"] = acrylic.TintOpacity;
                data["materialOpacity"] = acrylic.MaterialOpacity;
                data["fallback"] = Hex(acrylic.Fallback);
                break;
            default:
                throw new JsonException("Unsupported brush type.");
        }
    }

    internal static void Read(BrushModel model, JsonObject data) {
        BrushSpec? brush = Required<string>(data, "kind") switch {
            "none" => null,
            "solid" => new SolidSpec(ReadColor(data, "color")),
            "linear" => new LinearSpec([], ReadPoint(data["start"]), ReadPoint(data["end"])),
            "radial" => new RadialSpec([], ReadPoint(data["center"]), ReadPoint(data["origin"]),
                Required<double>(data, "radiusX"), Required<double>(data, "radiusY")),
            "image" => new ImageSpec(FileReference.Read(data, "path"), Choice<Stretch>(data, "stretch"),
                Choice<AlignmentX>(data, "alignmentX"), Choice<AlignmentY>(data, "alignmentY"),
                Required<double>(data, "zoom"), Required<double>(data, "offsetX"), Required<double>(data, "offsetY")),
            "acrylic" => new AcrylicSpec(ReadColor(data, "tint"), Required<double>(data, "tintOpacity"),
                Required<double>(data, "materialOpacity"), ReadColor(data, "fallback")),
            _ => throw new JsonException("Unknown brush kind.")
        };
        if (brush != null)
            brush = brush with { Opacity = Required<double>(data, "opacity") };
        Validate(brush, model);
        model.BaseValue = brush;

        // These are manual codec fields, not transient ModelFields. Don't retain
        // an old image dependency in extension state when the kind changes.
        data.Remove("kind");
        data.Remove("source");
        data.Remove("path");
        data.Remove("stretch");
        data.Remove("alignmentX");
        data.Remove("alignmentY");
    }

    static JsonObject Object(JsonNode? node) => node as JsonObject ?? throw new JsonException("Expected a brush object.");
    static JsonObject PointData(Point p) => new() { ["x"] = p.X, ["y"] = p.Y };
    static Point ReadPoint(JsonNode? node) {
        var data = Object(node);
        return new Point(Required<double>(data, "x"), Required<double>(data, "y"));
    }

    static string Hex(Color color) => $"#{color.ToUInt32():X8}";
    internal static Color ReadColor(JsonObject data, string key) {
        var hex = Required<string>(data, key);
        if (hex.Length != 9 || hex[0] != '#' ||
            !uint.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
            throw new JsonException("Expected #AARRGGBB.");
        return Color.FromUInt32(value);
    }

    static T Choice<T>(JsonObject data, string key) where T : struct, Enum {
        var name = Required<string>(data, key);
        return Enum.TryParse<T>(name, out var value) && Enum.GetName(value) == name
            ? value : throw new JsonException($"Invalid brush {key}.");
    }

    static void Validate(BrushSpec? brush, BrushModel model) {
        static bool Coordinate(double value) => value is >= -10 and <= 10;
        static bool Valid(Point point) => Coordinate(point.X) && Coordinate(point.Y);
        static bool Unit(double value) => value is >= 0 and <= 1;
        if (brush != null && (!Unit(brush.Opacity) || brush switch {
            LinearSpec l => !Valid(l.Start) || !Valid(l.End),
            RadialSpec r => !Valid(r.Center) || !Valid(r.Origin) || r.RadiusX is not (>= .001 and <= 10)
                || r.RadiusY is not (>= .001 and <= 10),
            ImageSpec i => !Enum.IsDefined(i.Stretch) || !Enum.IsDefined(i.AlignmentX)
                || !Enum.IsDefined(i.AlignmentY) || !Coordinate(i.OffsetX) || !Coordinate(i.OffsetY)
                || i.Zoom is not (>= .05 and <= 20),
            AcrylicSpec a => !Unit(a.TintOpacity) || !Unit(a.MaterialOpacity),
            _ => false
        }))
            throw new JsonException("Invalid brush parameters.");
        var stops = model.Stops.Items;
        if (brush is not GradientSpec && stops.Count == 0)
            return;
        if (stops.Count is < 2 or > 64)
            throw new JsonException("Expected 2–64 gradient stops.");
        double last = 0;
        foreach (var stop in stops) {
            if (!Unit(stop.Offset) || stop.Offset < last)
                throw new JsonException("Gradient stops must be ordered between 0 and 1.");
            last = stop.Offset;
        }
    }
}
