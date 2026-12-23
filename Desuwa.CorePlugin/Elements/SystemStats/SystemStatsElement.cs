using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.SystemStats;

public sealed partial class SystemStatsElement : Element, ITextElement {
    internal static readonly ModelField<bool> ShowCpuField = new("showCpu", "显示 CPU", true, ShowInInspector: false);
    internal static readonly ModelField<bool> ShowMemoryField = new("showMemory", "显示内存", true, ShowInInspector: false);
    internal static readonly ModelField<bool> ShowBatteryField = new("showBattery", "显示电池", true, ShowInInspector: false);
    internal static readonly ModelField<bool> ShowBarsField = new("showBars", "显示进度条", true, ShowInInspector: false);
    internal static readonly ModelField<bool> HorizontalField = new("horizontal", "横向排列", false, ShowInInspector: false);

    [ObservableProperty] public partial bool ShowCpu { get; set; } = true;
    [ObservableProperty] public partial bool ShowMemory { get; set; } = true;
    [ObservableProperty] public partial bool ShowBattery { get; set; } = true;
    [ObservableProperty] public partial bool ShowBars { get; set; } = true;
    [ObservableProperty] public partial bool Horizontal { get; set; }

    internal static SystemStatsElement CreateDefault() => CardDefaults.Apply(new SystemStatsElement(), 18, 14);
}
