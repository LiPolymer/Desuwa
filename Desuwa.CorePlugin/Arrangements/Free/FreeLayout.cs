using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Plugins;
using static Desuwa.CorePlugin.CorePlugin;

namespace Desuwa.CorePlugin.Arrangements.Free;

internal static class FreeLayout {
    internal static void Register(PluginBuilder builder) {
        builder.Arrangement<FreeArrangement>("free")
            .Catalog("自由布局")
            .Presenter(static (layout, context) => new FreeArrangementPresenter(layout, context))
            .PlacementGizmo<FreePlacementGizmo>()
            .PositionChild(static (layout, child, position) => {
                var placement = layout.GetPlacement(child);
                placement.HorizontalPin = HorizontalPin.Left;
                placement.VerticalPin = VerticalPin.Top;
                placement.Left = position.X;
                placement.Top = position.Y;
            })
            .Placement(static (layout, child) => layout.GetPlacement(child))
            // The presenter adds translation after layout; pin distances are not the driver base.
            .DriveNumber("offsetX", "偏移 X", min: -4096, max: 4096, unit: "DIP", clamp: false, defaultAmount: 24,
                readBase: static _ => 0)
            .DriveNumber("offsetY", "偏移 Y", min: -4096, max: 4096, unit: "DIP", clamp: false, defaultAmount: 24,
                readBase: static _ => 0)
            .State(write: WriteFreePlacement, read: ReadFreePlacement)
            .Inspector<FreePlacementInspector>("位置与尺寸 · 自由布局")
            .MultiInspector<FreePlacementMultiInspector>("对齐、分布与整体偏移");
    }

    static void WriteDimension(JsonObject data, string key, double? dimension) {
        if (dimension is { } value)
            data[key] = Dimension(value);
        else
            data.Remove(key);
    }

    static double? ReadDimension(JsonObject data, string key) =>
        data[key] == null ? null : Dimension(Required<double>(data, key));

    static double Dimension(double value) => value is >= FreePlacement.MinDimension and <= FreePlacement.MaxDimension
        ? value : throw new JsonException("Free placement dimensions must be between 1 and 16384 DIP.");

    static double Finite(double value) => double.IsFinite(value)
        ? value : throw new JsonException("Free placement coordinates must be finite.");

    static double Fraction(double value) => value is >= 0 and <= 1
        ? value : throw new JsonException("Relative placement must be between 0 and 1.");

    static double ReadOptionalFinite(JsonObject data, string key) =>
        data[key] == null ? 0 : Finite(Required<double>(data, key));

    static void WriteFreePlacement(FreePlacement placement, JsonObject data) {
        data.Remove("x");
        data.Remove("y");
        data.Remove("left");
        data.Remove("right");
        data.Remove("offsetX");
        data.Remove("relativeX");
        data.Remove("top");
        data.Remove("bottom");
        data.Remove("offsetY");
        data.Remove("relativeY");
        data.Remove("width");
        data.Remove("height");

        data["hPin"] = placement.HorizontalPin switch {
            HorizontalPin.Left => "left",
            HorizontalPin.Center => "center",
            HorizontalPin.Right => "right",
            HorizontalPin.Stretch => "stretch",
            HorizontalPin.Relative => "relative",
            _ => throw new JsonException("Invalid horizontal pin.")
        };
        data["vPin"] = placement.VerticalPin switch {
            VerticalPin.Top => "top",
            VerticalPin.Center => "center",
            VerticalPin.Bottom => "bottom",
            VerticalPin.Stretch => "stretch",
            VerticalPin.Relative => "relative",
            _ => throw new JsonException("Invalid vertical pin.")
        };

        switch (placement.HorizontalPin) {
            case HorizontalPin.Left:
                data["left"] = Finite(placement.Left);
                WriteDimension(data, "width", placement.Width);
                break;
            case HorizontalPin.Right:
                data["right"] = Finite(placement.Right);
                WriteDimension(data, "width", placement.Width);
                break;
            case HorizontalPin.Relative:
                data["relativeX"] = Fraction(placement.RelativeX);
                WriteDimension(data, "width", placement.Width);
                break;
            case HorizontalPin.Center:
                data["offsetX"] = Finite(placement.OffsetX);
                WriteDimension(data, "width", placement.Width);
                break;
            case HorizontalPin.Stretch:
                data["left"] = Finite(placement.Left);
                data["right"] = Finite(placement.Right);
                break;
        }

        switch (placement.VerticalPin) {
            case VerticalPin.Top:
                data["top"] = Finite(placement.Top);
                WriteDimension(data, "height", placement.Height);
                break;
            case VerticalPin.Bottom:
                data["bottom"] = Finite(placement.Bottom);
                WriteDimension(data, "height", placement.Height);
                break;
            case VerticalPin.Relative:
                data["relativeY"] = Fraction(placement.RelativeY);
                WriteDimension(data, "height", placement.Height);
                break;
            case VerticalPin.Center:
                data["offsetY"] = Finite(placement.OffsetY);
                WriteDimension(data, "height", placement.Height);
                break;
            case VerticalPin.Stretch:
                data["top"] = Finite(placement.Top);
                data["bottom"] = Finite(placement.Bottom);
                break;
        }
    }

    static void ReadFreePlacement(FreePlacement placement, JsonObject data) {
        if (!data.ContainsKey("hPin") && !data.ContainsKey("vPin") &&
            data.ContainsKey("x") && data.ContainsKey("y")) {
            var x = Finite(Required<double>(data, "x"));
            var y = Finite(Required<double>(data, "y"));
            placement.HorizontalPin = HorizontalPin.Left;
            placement.VerticalPin = VerticalPin.Top;
            placement.Left = x;
            placement.Top = y;
            placement.Width = ReadDimension(data, "width");
            placement.Height = ReadDimension(data, "height");
            return;
        }

        var hPin = data["hPin"] == null
            ? HorizontalPin.Left
            : Required<string>(data, "hPin") switch {
                "left" => HorizontalPin.Left,
                "center" => HorizontalPin.Center,
                "right" => HorizontalPin.Right,
                "stretch" => HorizontalPin.Stretch,
                "relative" => HorizontalPin.Relative,
                _ => throw new JsonException("Invalid horizontal pin.")
            };
        var vPin = data["vPin"] == null
            ? VerticalPin.Top
            : Required<string>(data, "vPin") switch {
                "top" => VerticalPin.Top,
                "center" => VerticalPin.Center,
                "bottom" => VerticalPin.Bottom,
                "stretch" => VerticalPin.Stretch,
                "relative" => VerticalPin.Relative,
                _ => throw new JsonException("Invalid vertical pin.")
            };

        placement.HorizontalPin = hPin;
        placement.VerticalPin = vPin;
        switch (hPin) {
            case HorizontalPin.Left:
                placement.Left = ReadOptionalFinite(data, "left");
                placement.Width = ReadDimension(data, "width");
                break;
            case HorizontalPin.Right:
                placement.Right = ReadOptionalFinite(data, "right");
                placement.Width = ReadDimension(data, "width");
                break;
            case HorizontalPin.Relative:
                placement.RelativeX = Fraction(Required<double>(data, "relativeX"));
                placement.Width = ReadDimension(data, "width");
                break;
            case HorizontalPin.Center:
                placement.OffsetX = ReadOptionalFinite(data, "offsetX");
                placement.Width = ReadDimension(data, "width");
                break;
            case HorizontalPin.Stretch:
                placement.Left = ReadOptionalFinite(data, "left");
                placement.Right = ReadOptionalFinite(data, "right");
                placement.Width = null;
                break;
        }

        switch (vPin) {
            case VerticalPin.Top:
                placement.Top = ReadOptionalFinite(data, "top");
                placement.Height = ReadDimension(data, "height");
                break;
            case VerticalPin.Bottom:
                placement.Bottom = ReadOptionalFinite(data, "bottom");
                placement.Height = ReadDimension(data, "height");
                break;
            case VerticalPin.Relative:
                placement.RelativeY = Fraction(Required<double>(data, "relativeY"));
                placement.Height = ReadDimension(data, "height");
                break;
            case VerticalPin.Center:
                placement.OffsetY = ReadOptionalFinite(data, "offsetY");
                placement.Height = ReadDimension(data, "height");
                break;
            case VerticalPin.Stretch:
                placement.Top = ReadOptionalFinite(data, "top");
                placement.Bottom = ReadOptionalFinite(data, "bottom");
                placement.Height = null;
                break;
        }
    }
}
