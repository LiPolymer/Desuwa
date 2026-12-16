using Desuwa.Media;

namespace Desuwa.CorePlugin.Elements.Video;

/// <summary>Runtime clocks for the names authored on video elements. The host
/// may share this service across live scenes; previews get a local instance.</summary>
public sealed class VideoSyncGroups : IServiceProvider {
    readonly Dictionary<string, VideoSyncClock> _clocks = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Names => _clocks.Keys;

    internal VideoSyncClock? Join(string groupName) {
        if (groupName.Length == 0)
            return null;
        if (!_clocks.TryGetValue(groupName, out var clock))
            _clocks.Add(groupName, clock = new VideoSyncClock());
        return clock;
    }

    object? IServiceProvider.GetService(Type serviceType) =>
        serviceType == typeof(VideoSyncGroups) ? this : null;
}
