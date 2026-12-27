using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.NowPlaying;

public enum NowPlayingLayout {
    Card,
    Compact,
    Vinyl
}

[Element("now-playing", "正在播放", "信息")]
public sealed partial class NowPlayingElement : Element, ITextElement {
    internal const double MinCornerRadius = 0;
    internal const double MaxCornerRadius = 64;

    static readonly PropertyType<NowPlayingLayout> LayoutType = Properties.Enum(
        (NowPlayingLayout.Card, "卡片布局"),
        (NowPlayingLayout.Compact, "紧凑条"),
        (NowPlayingLayout.Vinyl, "黑胶唱片"))
        .WithEditor(static (binding, ctx) => NowPlayingInspector.EditLayout(binding, ctx.Lifetime));

    bool SupportsAlbum => Layout != NowPlayingLayout.Compact;
    bool SupportsCoverCornerRadius => ShowCover && Layout != NowPlayingLayout.Vinyl;

    [ModelProperty("layout", "布局样式", Type = nameof(LayoutType), ShowInInspector = false)]
    public partial NowPlayingLayout Layout { get; set; } = NowPlayingLayout.Card;
    [ModelProperty("showCover", "显示封面", ShowInInspector = false)]
    public partial bool ShowCover { get; set; } = true;
    [ModelProperty("showArtist", "显示艺术家", ShowInInspector = false)]
    public partial bool ShowArtist { get; set; } = true;
    [ModelProperty("showAlbum", "显示专辑", ShowInInspector = false, Visible = nameof(SupportsAlbum))]
    public partial bool ShowAlbum { get; set; } = false;
    [ModelProperty("showProgress", "显示进度条", ShowInInspector = false)]
    public partial bool ShowProgress { get; set; } = true;
    [ModelProperty("showStatusBadge", "显示状态徽章", ShowInInspector = false)]
    public partial bool ShowStatusBadge { get; set; } = true;
    [ModelProperty("hideWhenIdle", "空闲时隐藏", ShowInInspector = false)]
    public partial bool HideWhenIdle { get; set; } = true;
    [ModelProperty("useCoverAccent", "使用封面强调色", ShowInInspector = false)]
    public partial bool UseCoverAccent { get; set; } = true;
    [ModelProperty("coverCornerRadius", "封面圆角", PropertyKind.Number, Min = MinCornerRadius, Max = MaxCornerRadius, Step = 1, LargeStep = 4, DragStep = 1, Unit = "DIP", Format = "0.##",
        ShowInInspector = false, Visible = nameof(SupportsCoverCornerRadius))]
    public partial double CoverCornerRadius { get; set; } = 10;

    internal static NowPlayingElement CreateDefault() => CardDefaults.Apply(new NowPlayingElement(), 14, 12);
}
