using Desuwa.Media;

namespace Desuwa.CorePlugin.Elements.Video;

/// <summary>Runtime clocks for the names authored on video elements. Scoped to
/// <see cref="Desuwa.Framework.Plugins.ServiceScope.Workspace"/> so live desktop scenes share
/// clocks while isolated previews fall back to a local instance.</summary>
public sealed class VideoSyncGroups {
    readonly Dictionary<string, VideoSyncClock> _clocks = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Names => _clocks.Keys;

    internal VideoSyncClock? Join(string groupName) {
        if (groupName.Length == 0)
            return null;
        if (!_clocks.TryGetValue(groupName, out var clock))
            _clocks.Add(groupName, clock = new VideoSyncClock());
        return clock;
    }
}
