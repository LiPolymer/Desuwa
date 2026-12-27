using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.SystemStats;

[Element("system-stats", "系统状态", "信息")]
public sealed partial class SystemStatsElement : Element, ITextElement {
    [ModelProperty("showCpu", "显示 CPU", ShowInInspector = false)]
    public partial bool ShowCpu { get; set; } = true;
    [ModelProperty("showMemory", "显示内存", ShowInInspector = false)]
    public partial bool ShowMemory { get; set; } = true;
    [ModelProperty("showBattery", "显示电池", ShowInInspector = false)]
    public partial bool ShowBattery { get; set; } = true;
    [ModelProperty("showBars", "显示进度条", ShowInInspector = false)]
    public partial bool ShowBars { get; set; } = true;
    [ModelProperty("horizontal", "横向排列", ShowInInspector = false)]
    public partial bool Horizontal { get; set; }

    internal static SystemStatsElement CreateDefault() => CardDefaults.Apply(new SystemStatsElement(), 18, 14);
}
