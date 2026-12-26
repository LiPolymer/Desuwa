using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.NowPlaying;

public enum NowPlayingLayout {
    Card,
    Compact,
    Vinyl
}

public sealed partial class NowPlayingElement : Element, ITextElement {
    internal const double MinCornerRadius = 0;
    internal const double MaxCornerRadius = 64;

    internal static readonly ModelField<NowPlayingLayout> LayoutField = new("layout", "布局样式",
        Properties.Enum(
            (NowPlayingLayout.Card, "卡片布局"),
            (NowPlayingLayout.Compact, "紧凑条"),
            (NowPlayingLayout.Vinyl, "黑胶唱片")),
        NowPlayingLayout.Card, showInInspector: false);
    internal static readonly ModelField<bool> ShowCoverField = new("showCover", "显示封面", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<bool> ShowArtistField = new("showArtist", "显示艺术家", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<bool> ShowAlbumField = new("showAlbum", "显示专辑", Properties.Boolean, false, showInInspector: false);
    internal static readonly ModelField<bool> ShowProgressField = new("showProgress", "显示进度条", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<bool> ShowStatusBadgeField = new("showStatusBadge", "显示状态徽章", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<bool> HideWhenIdleField = new("hideWhenIdle", "空闲时隐藏", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<bool> UseCoverAccentField = new("useCoverAccent", "使用封面强调色", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<double> CoverCornerRadiusField = new("coverCornerRadius", "封面圆角",
        Properties.Number.WithRange(MinCornerRadius, MaxCornerRadius).WithStep(1, largeStep: 4, dragStep: 1).WithUnit("DIP").WithFormat("0.##"),
        10, showInInspector: false);

    [ObservableProperty] public partial NowPlayingLayout Layout { get; set; } = NowPlayingLayout.Card;
    [ObservableProperty] public partial bool ShowCover { get; set; } = true;
    [ObservableProperty] public partial bool ShowArtist { get; set; } = true;
    [ObservableProperty] public partial bool ShowAlbum { get; set; } = false;
    [ObservableProperty] public partial bool ShowProgress { get; set; } = true;
    [ObservableProperty] public partial bool ShowStatusBadge { get; set; } = true;
    [ObservableProperty] public partial bool HideWhenIdle { get; set; } = true;
    [ObservableProperty] public partial bool UseCoverAccent { get; set; } = true;
    [ObservableProperty] public partial double CoverCornerRadius { get; set; } = 10;

    internal static NowPlayingElement CreateDefault() => CardDefaults.Apply(new NowPlayingElement(), 14, 12);
}
