using System.Diagnostics;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Elements.Slideshow;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Sources.Media;

internal sealed class ImageDiagnosticsProbe : IDiagnosticsProbe {
    readonly record struct Counters(long Frames, long DecodeTicks);
    Dictionary<ImagePlayback, Counters> _last = [], _current = [];

    public DiagnosticsContribution? Sample(IReadOnlyList<SceneSurface> surfaces, double elapsedSeconds) {
        long frames = 0, ticks = 0;
        bool comparable = elapsedSeconds > 0;
        foreach (var surface in surfaces) {
            foreach (var host in surface.Hosts) {
                var playback = host.View switch {
                    MediaView image => image.ImagePlayback,
                    SlideshowView slides => slides.Playback,
                    _ => null
                };
                if (playback is not { Animated: true } || !_current.TryAdd(playback,
                    new Counters(playback.Published, playback.DecodeTicks)))
                    continue;
                if (!_last.TryGetValue(playback, out var previous)) {
                    comparable = false;
                    continue;
                }
                frames += playback.Published - previous.Frames;
                ticks += playback.DecodeTicks - previous.DecodeTicks;
            }
        }
        comparable &= _last.Count == _current.Count;
        (_last, _current) = (_current, _last);
        _current.Clear();
        if (_last.Count == 0)
            return null;
        return new DiagnosticsContribution("全桌面动图播放器", $"共 {_last.Count} 个实例", [
            new("发布（帧/秒）", comparable ? $"{frames / elapsedSeconds:0.0}" : "—"),
            new("平均解码（毫秒/帧）", comparable && frames > 0 ? $"{ticks * 1000d / Stopwatch.Frequency / frames:0.00}" : "—")
        ], ["包含幻灯片中的动图。共享播放器只统计一次，解码耗时包含生成位图，不含首帧。"]);
    }

    public void Dispose() {
        _last.Clear();
        _current.Clear();
    }
}
