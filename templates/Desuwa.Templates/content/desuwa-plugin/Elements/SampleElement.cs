using Avalonia.Media;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace DesuwaPlugin.Elements;

[Element("sample-card", "示例卡片", "示例")]
public sealed partial class SampleElement : Element {
    [ModelProperty("message", "显示文本", NonEmpty = true)]
    public partial string Message { get; set; } = "Hello from Desuwa Plugin!";

    [ModelProperty("accent", "文字颜色", Drivable = true)]
    public partial Color Accent { get; set; } = Color.Parse("#FF38BDF8");

    [ModelProperty("opacity", "不透明度", PropertyKind.Ratio, Drivable = true)]
    public partial double BannerOpacity { get; set; } = 0.95;
}
