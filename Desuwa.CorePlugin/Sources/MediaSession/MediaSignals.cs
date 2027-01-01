using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Sources.MediaSession;

[Driver("media-title", "正在播放 · 标题", "媒体")]
public sealed class MediaTitleDriver : Driver { }

[Driver("media-artist", "正在播放 · 艺术家", "媒体")]
public sealed class MediaArtistDriver : Driver { }

[Driver("media-progress", "正在播放 · 进度", "媒体")]
public sealed class MediaProgressDriver : Driver { }

internal static class MediaSignals {
    internal static void Register(PluginBuilder builder) {
        RegisterText<MediaTitleDriver>(builder, static snapshot => snapshot.Title);
        RegisterText<MediaArtistDriver>(builder, static snapshot => snapshot.Artist);
        builder.Driver<MediaProgressDriver>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.Timer, FontSize = 14 })
            .Input(DriverValueKind.Number)
            .Output(DriverValueKind.Number)
            .Activity(PresentationActivity.Animated, liveOnly: true)
            .Runtime(static (_, context) => new ProgressRuntime(context.Services.Get<MediaSessionService>()));

        builder.Signal("media-session", "正在播放",
            new SignalOutput("cover", "封面", "desuwa.core:media-cover"),
            new SignalOutput("title", "标题", "desuwa.core:media-title"),
            new SignalOutput("artist", "艺术家", "desuwa.core:media-artist"),
            new SignalOutput("progress", "进度", "desuwa.core:media-progress"));
    }

    static void RegisterText<T>(PluginBuilder builder, Func<MediaSessionSnapshot, string> select) where T : Driver, new() {
        builder.Driver<T>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.MusicNote2Play, FontSize = 14 })
            .Input(DriverValueKind.String)
            .Output(DriverValueKind.String)
            .Activity(PresentationActivity.Static, liveOnly: true)
            .Runtime((_, context) => new TextRuntime(context.Services.Get<MediaSessionService>(), select));
    }

    internal static DriverValue Progress(MediaSessionSnapshot snapshot, DateTimeOffset now, DriverValue input, out bool needsMore) {
        needsMore = false;
        if (!snapshot.HasActiveMedia || snapshot.Duration <= TimeSpan.Zero) return input;
        var position = snapshot.GetInterpolatedPosition(now);
        needsMore = snapshot.State == MediaPlaybackState.Playing && position < snapshot.Duration;
        return DriverValue.FromNumber((double)position.Ticks / snapshot.Duration.Ticks);
    }

    internal static DriverValue Text(string? value, DriverValue input) =>
        string.IsNullOrWhiteSpace(value) ? input : DriverValue.FromString(value);

    abstract class Runtime(MediaSessionService? service) : IDriverRuntime {
        bool _active;
        protected MediaSessionSnapshot Snapshot { get; private set; } = MediaSessionSnapshot.Empty;
        public event Action? Woke;

        public void SetActive(bool active) {
            if (service == null || _active == active) return;
            _active = active;
            if (active) {
                service.Updated += OnUpdate;
                Snapshot = service.Current;
            } else {
                service.Updated -= OnUpdate;
                Snapshot = MediaSessionSnapshot.Empty;
            }
        }

        void OnUpdate(MediaSessionSnapshot snapshot) {
            if (!_active) return;
            var previous = Snapshot;
            Snapshot = snapshot;
            if (Changed(previous, snapshot)) Woke?.Invoke();
        }

        protected abstract bool Changed(MediaSessionSnapshot previous, MediaSessionSnapshot current);
        public abstract DriverValue Sample(in DriverSampleContext context, out bool needsMore);
        public void Dispose() => SetActive(false);
    }

    sealed class TextRuntime(MediaSessionService? service, Func<MediaSessionSnapshot, string> select) : Runtime(service) {
        string? Value(MediaSessionSnapshot snapshot) => snapshot.HasActiveMedia ? select(snapshot) : null;

        protected override bool Changed(MediaSessionSnapshot previous, MediaSessionSnapshot current) =>
            Value(previous) != Value(current);

        public override DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            return Text(Value(Snapshot), context.Input);
        }
    }

    sealed class ProgressRuntime(MediaSessionService? service) : Runtime(service) {
        protected override bool Changed(MediaSessionSnapshot previous, MediaSessionSnapshot current) =>
            previous.State != current.State || previous.HasActiveMedia != current.HasActiveMedia ||
            previous.Position != current.Position || previous.Duration != current.Duration ||
            previous.PositionTimestamp != current.PositionTimestamp;

        public override DriverValue Sample(in DriverSampleContext context, out bool needsMore) =>
            Progress(Snapshot, DateTimeOffset.UtcNow, context.Input, out needsMore);
    }
}
