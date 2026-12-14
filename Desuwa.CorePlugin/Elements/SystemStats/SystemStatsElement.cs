using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements.SystemStats;

public sealed partial class SystemStatsElement : Element, ITextElement {
    [ObservableProperty] public partial bool ShowCpu { get; set; } = true;
    [ObservableProperty] public partial bool ShowMemory { get; set; } = true;
    [ObservableProperty] public partial bool ShowBattery { get; set; } = true;
    [ObservableProperty] public partial bool ShowBars { get; set; } = true;
    [ObservableProperty] public partial bool Horizontal { get; set; }

    internal static SystemStatsElement CreateDefault() => CardDefaults.Apply(new SystemStatsElement(), 18, 14);
}

internal static class SystemStatsState {
    internal static void Write(SystemStatsElement stats, JsonObject data) {
        data["showCpu"] = stats.ShowCpu;
        data["showMemory"] = stats.ShowMemory;
        data["showBattery"] = stats.ShowBattery;
        data["showBars"] = stats.ShowBars;
        data["horizontal"] = stats.Horizontal;
    }

    internal static void Read(SystemStatsElement stats, JsonObject data) {
        var cpu = CorePlugin.Required<bool>(data, "showCpu");
        var memory = CorePlugin.Required<bool>(data, "showMemory");
        var battery = CorePlugin.Required<bool>(data, "showBattery");
        var bars = CorePlugin.Required<bool>(data, "showBars");
        var horizontal = CorePlugin.Required<bool>(data, "horizontal");

        stats.ShowCpu = cpu;
        stats.ShowMemory = memory;
        stats.ShowBattery = battery;
        stats.ShowBars = bars;
        stats.Horizontal = horizontal;
    }
}
