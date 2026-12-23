using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Slideshow;

public sealed partial class SlideshowElement : Element {
    internal const int MinIntervalSeconds = 3;
    internal const int MaxIntervalSeconds = 86_400;
    internal const int MaxTransitionMs = 5_000;

    internal static readonly ModelField<bool> ShuffleField = new("shuffle", "随机播放", false, ShowInInspector: false);

    public override PresentationActivity Activity => PresentationActivity.Animated;

    [ObservableProperty] public partial FileReference? Source { get; set; }
    [ObservableProperty] public partial int IntervalSeconds { get; set; } = 30;
    [ObservableProperty] public partial int TransitionMs { get; set; } = 1200;
    [ObservableProperty] public partial bool Shuffle { get; set; }
    [ObservableProperty] public partial Stretch Stretch { get; set; } = Stretch.UniformToFill;
    [ObservableProperty] public partial AlignmentX AlignmentX { get; set; } = AlignmentX.Center;
    [ObservableProperty] public partial AlignmentY AlignmentY { get; set; } = AlignmentY.Center;

    internal event Action? SkipRequested;
    internal void RequestNext() => SkipRequested?.Invoke();
}

internal static class SlideshowState {
    internal static void Write(SlideshowElement slideshow, JsonObject data) {
        FileReference.Write(data, slideshow.Source, "folderPath");
        data["intervalSeconds"] = ValidateInterval(slideshow.IntervalSeconds);
        data["transitionMs"] = ValidateTransition(slideshow.TransitionMs);
        data["stretch"] = slideshow.Stretch.ToString();
        data["alignmentX"] = slideshow.AlignmentX.ToString();
        data["alignmentY"] = slideshow.AlignmentY.ToString();
    }

    internal static void Read(SlideshowElement slideshow, JsonObject data) {
        var source = FileReference.Read(data, "folderPath");
        var interval = ValidateInterval(CorePlugin.Required<int>(data, "intervalSeconds"));
        var transition = ValidateTransition(CorePlugin.Required<int>(data, "transitionMs"));
        var stretch = Choice<Stretch>(data, "stretch");
        var alignX = Choice<AlignmentX>(data, "alignmentX");
        var alignY = Choice<AlignmentY>(data, "alignmentY");

        slideshow.Source = source;
        slideshow.IntervalSeconds = interval;
        slideshow.TransitionMs = transition;
        slideshow.Stretch = stretch;
        slideshow.AlignmentX = alignX;
        slideshow.AlignmentY = alignY;
    }

    static int ValidateInterval(int value) =>
        value is >= SlideshowElement.MinIntervalSeconds and <= SlideshowElement.MaxIntervalSeconds
            ? value
            : throw new JsonException($"Expected 'intervalSeconds' between {SlideshowElement.MinIntervalSeconds} and {SlideshowElement.MaxIntervalSeconds}.");

    static int ValidateTransition(int value) =>
        value is >= 0 and <= SlideshowElement.MaxTransitionMs
            ? value
            : throw new JsonException($"Expected 'transitionMs' between 0 and {SlideshowElement.MaxTransitionMs}.");

    static T Choice<T>(JsonObject data, string key) where T : struct, Enum {
        var name = CorePlugin.Required<string>(data, key);
        return Enum.TryParse<T>(name, out var value) && Enum.GetName(value) == name
            ? value : throw new JsonException($"Invalid slideshow {key}.");
    }
}
