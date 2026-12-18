using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements.Pattern;

public enum PatternKind { Dots, Crosses, Grid, Rules }

public sealed partial class PatternElement : Element {
    internal const int MinPitch = 4, MaxPitch = 256;
    internal const int MinWeight = 1, MaxWeight = 50;
    internal const int MaxMotifAngle = 180;

    [ObservableProperty] public partial PatternKind Kind { get; set; } = PatternKind.Dots;
    [ObservableProperty] public partial double Pitch { get; set; } = 24;
    [ObservableProperty] public partial double WeightPercent { get; set; } = 8;
    [ObservableProperty] public partial double MotifAngle { get; set; }
    [ObservableProperty] public partial Color Color { get; set; } = Color.FromArgb(96, 255, 255, 255);
}

internal static class PatternState {
    internal static void Write(PatternElement model, JsonObject data) {
        data["kind"] = model.Kind switch {
            PatternKind.Dots => "dots", PatternKind.Crosses => "crosses",
            PatternKind.Grid => "grid", PatternKind.Rules => "rules",
            _ => throw new JsonException("Unknown pattern.")
        };
        data["pitch"] = Pitch(model.Pitch);
        data["weightPercent"] = Weight(model.WeightPercent);
        data["color"] = $"#{model.Color.ToUInt32():X8}";
        if (model.MotifAngle != 0)
            data["motifAngle"] = MotifAngle(model.MotifAngle);
        else
            data.Remove("motifAngle");
    }

    internal static void Read(PatternElement model, JsonObject data) {
        model.Kind = CorePlugin.Required<string>(data, "kind") switch {
            "dots" => PatternKind.Dots, "crosses" => PatternKind.Crosses,
            "grid" => PatternKind.Grid, "rules" => PatternKind.Rules,
            _ => throw new JsonException("Unknown pattern.")
        };
        model.Pitch = Pitch(CorePlugin.Required<double>(data, "pitch"));
        model.WeightPercent = Weight(CorePlugin.Required<double>(data, "weightPercent"));
        model.Color = BrushState.ReadColor(data, "color");
        model.MotifAngle = data.ContainsKey("motifAngle")
            ? MotifAngle(CorePlugin.Required<double>(data, "motifAngle")) : 0;
    }

    static double Pitch(double value) => value is >= PatternElement.MinPitch and <= PatternElement.MaxPitch
        ? value : throw new JsonException("Invalid pattern pitch.");

    static double Weight(double value) => value is >= PatternElement.MinWeight and <= PatternElement.MaxWeight
        ? value : throw new JsonException("Invalid pattern weight.");

    static double MotifAngle(double value) => value is >= -PatternElement.MaxMotifAngle and <= PatternElement.MaxMotifAngle
        ? value : throw new JsonException("Invalid pattern motif angle.");
}
