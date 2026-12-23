using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Pattern;

public enum PatternKind { Dots, Crosses, Grid, Rules }

public sealed partial class PatternElement : Element {
    internal const int MinPitch = 4, MaxPitch = 256;
    internal const int MinWeight = 1, MaxWeight = 50;
    internal const int MaxMotifAngle = 180;

    internal static readonly ModelField<double> PitchField = new("pitch", "间距", 24,
        MinPitch, MaxPitch, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("pitch", "间距", MinPitch, MaxPitch, "DIP", defaultAmount: 8));
    internal static readonly ModelField<double> WeightPercentField = new("weightPercent", "粗细", 8,
        MinWeight, MaxWeight, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("weightPercent", "粗细", MinWeight, MaxWeight, "%", defaultAmount: 4));
    internal static readonly ModelField<double> MotifAngleField = new("motifAngle", "单元角度", 0,
        -MaxMotifAngle, MaxMotifAngle, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("motifAngle", "单元角度", -MaxMotifAngle, MaxMotifAngle, "°", defaultAmount: 15));
    internal static readonly ModelField<Color> ColorField = new("color", "颜色", Color.FromArgb(96, 255, 255, 255),
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Color("color", "颜色"));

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
    }

    internal static void Read(PatternElement model, JsonObject data) {
        model.Kind = CorePlugin.Required<string>(data, "kind") switch {
            "dots" => PatternKind.Dots, "crosses" => PatternKind.Crosses,
            "grid" => PatternKind.Grid, "rules" => PatternKind.Rules,
            _ => throw new JsonException("Unknown pattern.")
        };
    }
}
