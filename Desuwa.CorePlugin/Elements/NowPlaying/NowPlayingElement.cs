using System.Text.Json;
using System.Text.Json.Nodes;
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

    internal static readonly ModelField<bool> ShowCoverField = new("showCover", "显示封面", true, ShowInInspector: false);
    internal static readonly ModelField<bool> ShowArtistField = new("showArtist", "显示艺术家", true, ShowInInspector: false);
    internal static readonly ModelField<bool> ShowAlbumField = new("showAlbum", "显示专辑", false, ShowInInspector: false);
    internal static readonly ModelField<bool> ShowProgressField = new("showProgress", "显示进度条", true, ShowInInspector: false);
    internal static readonly ModelField<bool> ShowStatusBadgeField = new("showStatusBadge", "显示状态徽章", true, ShowInInspector: false);
    internal static readonly ModelField<bool> HideWhenIdleField = new("hideWhenIdle", "空闲时隐藏", true, ShowInInspector: false);
    internal static readonly ModelField<bool> UseCoverAccentField = new("useCoverAccent", "使用封面强调色", true, ShowInInspector: false);
    internal static readonly ModelField<double> CoverCornerRadiusField = new("coverCornerRadius", "封面圆角", 10,
        MinCornerRadius, MaxCornerRadius, ShowInInspector: false);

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

internal static class NowPlayingState {
    internal static void Write(NowPlayingElement element, JsonObject data) {
        data["layout"] = element.Layout switch {
            NowPlayingLayout.Card => "card",
            NowPlayingLayout.Compact => "compact",
            NowPlayingLayout.Vinyl => "vinyl",
            _ => throw new JsonException("Invalid now-playing layout.")
        };
    }

    internal static void Read(NowPlayingElement element, JsonObject data) {
        element.Layout = CorePlugin.Required<string>(data, "layout") switch {
            "card" => NowPlayingLayout.Card,
            "compact" => NowPlayingLayout.Compact,
            "vinyl" => NowPlayingLayout.Vinyl,
            _ => throw new JsonException("Invalid now-playing layout.")
        };
    }
}
