using System.ComponentModel.DataAnnotations;
using Avalonia.Media;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.SamplePlugin;

public enum GreetingTone {
    [Display(Name = "柔和")] Soft,
    [Display(Name = "醒目")] Bold
}

[Element("greeting-banner", "问候横幅", "示例")]
public sealed partial class GreetingBannerElement : Element {
    [ModelProperty("message", "问候语", NonEmpty = true)]
    public partial string Message { get; set; } = "Hello from external plugin!";

    [ModelProperty("tone", "风格")]
    public partial GreetingTone Tone { get; set; } = GreetingTone.Soft;

    [ModelProperty("accent", "强调色", Drivable = true)]
    public partial Color Accent { get; set; } = Color.Parse("#FF38BDF8");

    [ModelProperty("opacity", "不透明度", PropertyKind.Ratio, Drivable = true)]
    public partial double BannerOpacity { get; set; } = 0.95;
}
