using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements.NowPlaying;

public enum NowPlayingLayout {
    Card,
    Compact,
    Vinyl
}

public sealed partial class NowPlayingElement : Element, ITextElement {
    internal const double MinCornerRadius = 0;
    internal const double MaxCornerRadius = 64;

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
        data["showCover"] = element.ShowCover;
        data["showArtist"] = element.ShowArtist;
        data["showAlbum"] = element.ShowAlbum;
        data["showProgress"] = element.ShowProgress;
        data["showStatusBadge"] = element.ShowStatusBadge;
        data["hideWhenIdle"] = element.HideWhenIdle;
        data["useCoverAccent"] = element.UseCoverAccent;
        data["coverCornerRadius"] = ValidateCornerRadius(element.CoverCornerRadius);
    }

    internal static void Read(NowPlayingElement element, JsonObject data) {
        var layout = CorePlugin.Required<string>(data, "layout") switch {
            "card" => NowPlayingLayout.Card,
            "compact" => NowPlayingLayout.Compact,
            "vinyl" => NowPlayingLayout.Vinyl,
            _ => throw new JsonException("Invalid now-playing layout.")
        };
        var showCover = CorePlugin.Required<bool>(data, "showCover");
        var showArtist = CorePlugin.Required<bool>(data, "showArtist");
        var showAlbum = CorePlugin.Required<bool>(data, "showAlbum");
        var showProgress = CorePlugin.Required<bool>(data, "showProgress");
        var showStatusBadge = CorePlugin.Required<bool>(data, "showStatusBadge");
        var hideWhenIdle = CorePlugin.Required<bool>(data, "hideWhenIdle");
        var useCoverAccent = CorePlugin.Required<bool>(data, "useCoverAccent");
        var cornerRadius = ValidateCornerRadius(CorePlugin.Required<double>(data, "coverCornerRadius"));

        element.Layout = layout;
        element.ShowCover = showCover;
        element.ShowArtist = showArtist;
        element.ShowAlbum = showAlbum;
        element.ShowProgress = showProgress;
        element.ShowStatusBadge = showStatusBadge;
        element.HideWhenIdle = hideWhenIdle;
        element.UseCoverAccent = useCoverAccent;
        element.CoverCornerRadius = cornerRadius;
    }

    static double ValidateCornerRadius(double value) =>
        double.IsFinite(value) && value is >= NowPlayingElement.MinCornerRadius and <= NowPlayingElement.MaxCornerRadius
            ? value
            : throw new JsonException($"Invalid coverCornerRadius: {value}.");
}
