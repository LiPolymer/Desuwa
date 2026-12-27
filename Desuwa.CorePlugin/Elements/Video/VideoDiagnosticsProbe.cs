using System.Diagnostics;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Video;

// Screens receive frames independently, but several views (even on different
// screens) can consume one player's published images.
internal sealed class VideoDiagnosticsProbe : IDiagnosticsProbe {
    const string Explanation = "共享播放器只统计一次。GPU 输出表示使用共享纹理，不等于硬件解码。下方各屏分别统计收到的视频帧。切换播放器时速率显示为「—」。";

    readonly record struct ViewCounters(SceneSurface Surface, VideoPlaybackMetrics? Player, long Presented);
    readonly record struct PlayerCounters(long Updates, long Skipped, long Published, long SoftwareBytes,
        long Replaced, long ImportTicks, long Imports);

    sealed class Counters {
        internal readonly Dictionary<SceneSurface, int> SurfaceVideos = [];
        internal readonly Dictionary<MediaView, ViewCounters> Videos = [];
        internal readonly Dictionary<VideoPlaybackMetrics, PlayerCounters> Players = new(ReferenceEqualityComparer.Instance);

        internal void Clear() {
            SurfaceVideos.Clear();
            Videos.Clear();
            Players.Clear();
        }
    }

    Counters _last = new(), _current = new();
    readonly Dictionary<(string? Decoder, bool? GpuOutput), int> _decoders = [];
    bool _hasLast;

    public DiagnosticsContribution Sample(IReadOnlyList<SceneSurface> surfaces, double elapsedSeconds) {
        bool hasPrevious = _hasLast && elapsedSeconds > 0;
        var summaries = new Dictionary<SceneSurface, string>(surfaces.Count);

        foreach (var surface in surfaces) {
            if (_current.SurfaceVideos.ContainsKey(surface))
                continue;

            int videos = 0, ready = 0, errors = 0;
            long? presented = 0;
            foreach (var host in surface.Hosts) {
                if (host.View is not MediaView { IsVideo: true } video)
                    continue;
                videos++;
                if (video.HasError)
                    errors++;
                else if (video.IsReady)
                    ready++;

                var player = video.Playback;
                var count = video.PresentedFrames;
                _current.Videos[video] = new(surface, player, count);
                if (_last.Videos.TryGetValue(video, out var before) && ReferenceEquals(before.Surface, surface) &&
                    ReferenceEquals(before.Player, player) && count >= before.Presented)
                    presented += count - before.Presented;
                else
                    presented = null;

                if (player != null && !_current.Players.ContainsKey(player))
                    _current.Players.Add(player, new(player.Updates, player.Skipped,
                        player.Published, player.SoftwareBytes, player.Replaced, player.ImportTicks, player.Imports));
            }

            _current.SurfaceVideos.Add(surface, videos);
            if (videos == 0) {
                summaries[surface] = "无视频";
                continue;
            }

            double? videoFrames = hasPrevious &&
                _last.SurfaceVideos.TryGetValue(surface, out var previousVideos) &&
                previousVideos == videos && presented.HasValue
                ? presented.Value / elapsedSeconds : null;
            var rate = videoFrames is { } frames ? $"{frames:0.0} 帧/秒" : "—";
            var summary = $"视频就绪 {ready}/{videos} · 本屏交付 {rate}";
            if (errors > 0)
                summary += $" · {errors} 路异常";
            summaries[surface] = summary;
        }

        var contribution = BuildContribution(hasPrevious, elapsedSeconds, summaries);
        (_last, _current) = (_current, _last);
        _current.Clear();
        _hasLast = true;
        return contribution;
    }

    DiagnosticsContribution BuildContribution(bool hasPrevious, double elapsedSeconds,
        Dictionary<SceneSurface, string> summaries) {
        int active = 0, gpu = 0, total = _current.Players.Count;
        // A partial delta would understate work when a player disappeared or
        // was replaced. Changing only the mirrors leaves this interval valid.
        bool comparable = hasPrevious && total == _last.Players.Count;
        long updates = 0, skipped = 0, published = 0, bytes = 0;
        long replaced = 0, importTicks = 0, imports = 0;
        _decoders.Clear();

        foreach (var (player, now) in _current.Players) {
            if (player.IsActive)
                active++;
            if (player.GpuOutput)
                gpu++;
            (string?, bool?) decoder = (player.Decoder, player.Published > 0 ? player.GpuOutput : null);
            _decoders[decoder] = _decoders.GetValueOrDefault(decoder) + 1;
            if (!comparable || !_last.Players.TryGetValue(player, out var before)) {
                comparable = false;
                continue;
            }
            updates += now.Updates - before.Updates;
            skipped += now.Skipped - before.Skipped;
            published += now.Published - before.Published;
            bytes += now.SoftwareBytes - before.SoftwareBytes;
            replaced += now.Replaced - before.Replaced;
            importTicks += now.ImportTicks - before.ImportTicks;
            imports += now.Imports - before.Imports;
        }

        string decoderSummary = _decoders.Count == 0 ? "—" : string.Join(" · ", _decoders
            .OrderBy(group => group.Key.Decoder, StringComparer.Ordinal).ThenBy(group => group.Key.GpuOutput)
            .Select(group => {
                var (decoder, output) = group.Key;
                var outputName = output switch { true => "GPU", false => "软件", null => "未出帧" };
                return $"{decoder ?? "未知"} / {outputName} ×{group.Value}";
            }));

        DiagnosticsMetric[] metrics = comparable
            ? [
                new("画面更新（次/秒）", Rate(updates / elapsedSeconds)),
                new("跳过绘制（帧/秒）", Rate(skipped / elapsedSeconds)),
                new("待发布帧被替换（帧/秒）", Rate(replaced / elapsedSeconds)),
                new("GPU 导入往返（毫秒/帧）", imports > 0 ? Rate(importTicks * 1000d / Stopwatch.Frequency / imports) : "—"),
                new("发布（帧/秒）", Rate(published / elapsedSeconds)),
                new("软件输出（MiB/s）", Rate(bytes / elapsedSeconds / 1048576))
            ]
            : [
                new("画面更新（次/秒）", "—"),
                new("跳过绘制（帧/秒）", "—"),
                new("待发布帧被替换（帧/秒）", "—"),
                new("GPU 导入往返（毫秒/帧）", "—"),
                new("发布（帧/秒）", "—"),
                new("软件输出（MiB/s）", "—")
            ];

        return new DiagnosticsContribution(
            Title: "全桌面视频播放器",
            HeaderSummary: $"活跃 {active} / 共 {total} 个实例 · GPU 输出 {gpu}",
            Metrics: metrics,
            Details: [$"实际解码器 / 最近输出 · {decoderSummary}", Explanation],
            SurfaceSummaries: summaries);
    }

    static string Rate(double value) => $"{value:0.0}";

    public void Dispose() {
        _last.Clear();
        _current.Clear();
        _decoders.Clear();
        _hasLast = false;
    }
}
