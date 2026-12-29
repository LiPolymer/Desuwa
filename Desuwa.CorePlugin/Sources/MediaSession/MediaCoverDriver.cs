using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Sources.MediaSession;

[Driver("media-cover", "正在播放 · 封面", "媒体")]
public sealed class MediaCoverDriver : Driver {
    internal static void Register(PluginBuilder builder) {
        builder.Driver<MediaCoverDriver>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.Image, FontSize = 14 })
            .Input(DriverValueKind.Resource)
            .Output(MediaFiles.Image)
            .Activity(PresentationActivity.Static, liveOnly: true)
            .Runtime(static (_, context) => new Runtime(context.Services.Get<MediaSessionService>()));
    }

    sealed class Runtime(MediaSessionService? service) : IDriverRuntime {
        bool _active;
        PublishedResourceReference? _cover;
        public event Action? Woke;

        public void SetActive(bool active) {
            if (service == null || _active == active) return;
            _active = active;
            if (active) {
                service.Updated += OnUpdate;
                _cover = service.Cover;
            } else {
                service.Updated -= OnUpdate;
                _cover = null;
            }
        }

        void OnUpdate(MediaSessionSnapshot snapshot) {
            if (!_active || ReferenceEquals(service!.Cover, _cover)) return;
            _cover = service.Cover;
            Woke?.Invoke();
        }

        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            return _cover == null ? context.Input : DriverValue.FromResource(MediaFiles.Image, _cover);
        }

        public void Dispose() => SetActive(false);
    }
}
