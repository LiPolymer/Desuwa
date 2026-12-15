using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Models;
using Desuwa.Services;

namespace Desuwa.ViewModels;

public sealed partial class DiagnosticsViewModel : ViewModelBase {
    readonly DesktopService _desktop;
    CancellationTokenSource? _run;
    bool _visible;
    bool _collecting;
    DisplayMetrics[] _metrics = [];

    [ObservableProperty] public partial string Status { get; private set; } = "";
    [ObservableProperty] public partial string ActionLabel { get; private set; } = "采集 10 秒基线";
    [ObservableProperty] public partial bool HasSample { get; private set; }
    [ObservableProperty] public partial bool Frozen { get; private set; }
    [ObservableProperty] public partial string Cpu { get; private set; } = "—";
    [ObservableProperty] public partial string Gpu { get; private set; } = "—";
    [ObservableProperty] public partial string Decode { get; private set; } = "—";
    [ObservableProperty] public partial string Memory { get; private set; } = "—";
    [ObservableProperty] public partial string Managed { get; private set; } = "—";
    [ObservableProperty] public partial string Allocation { get; private set; } = "—";
    [ObservableProperty] public partial string Collections { get; private set; } = "—";
    [ObservableProperty] public partial string Players { get; private set; } = "—";
    [ObservableProperty] public partial string Decoders { get; private set; } = "—";
    [ObservableProperty] public partial string Updates { get; private set; } = "—";
    [ObservableProperty] public partial string Skipped { get; private set; } = "—";
    [ObservableProperty] public partial string Published { get; private set; } = "—";
    [ObservableProperty] public partial string SoftwareRate { get; private set; } = "—";
    [ObservableProperty] public partial DisplayDiagnostics[] Screens { get; private set; } = [];

    internal DiagnosticsViewModel(DesktopService desktop) => _desktop = desktop;

    internal void SetVisible(bool visible) {
        if (_visible == visible)
            return;
        _visible = visible;
        if (Frozen)
            return;
        if (visible) {
            Start(baseline: false);
        } else {
            _run?.Cancel();
            HasSample = false;
        }
    }

    [RelayCommand]
    void ToggleBaseline() {
        if (_visible)
            Start(baseline: !Frozen && !_collecting);
    }

    void Start(bool baseline) {
        _run?.Cancel();
        _run = new CancellationTokenSource();
        Frozen = HasSample = false;
        _collecting = baseline;
        Status = baseline ? "正在采集 10 秒基线，请保持此页可见" : "正在读取进程数据…";
        ActionLabel = baseline ? "取消采集" : "采集 10 秒基线";
        Cpu = Gpu = Decode = Memory = Managed = Allocation = Collections = "—";
        Players = Decoders = Updates = Skipped = Published = SoftwareRate = "—";
        _ = SampleAsync(_run, baseline);
    }

    async Task SampleAsync(CancellationTokenSource source, bool baseline) {
        var token = source.Token;
        var sampler = _desktop.CreateSampler();
        try {
            using var process = await Task.Run(() => new ProcessSampler(), token);
            token.ThrowIfCancellationRequested();
            ReadScreens(sampler);
            if (baseline) {
                // Let the layout and the initial PDH lookup settle outside the measured interval.
                await Task.Run(process.Sample, token);
                await Task.Delay(500, token);
            }
            await Task.Run(process.Sample, token);
            token.ThrowIfCancellationRequested();
            sampler.Sample(_desktop.Displays, EnsureCapacity());
            do {
                // Take just two readings for a baseline. Redrawing the diagnostics
                // window every second would itself contribute to the measurement.
                await Task.Delay(TimeSpan.FromSeconds(baseline ? 10 : 1), token);
                var sample = await Task.Run(process.Sample, token);
                token.ThrowIfCancellationRequested();
                ReadScreens(sampler);
                Cpu = Percent(sample.CpuPercent);
                Gpu = Percent(sample.GpuPercent);
                Decode = Percent(sample.DecodePercent);
                Memory = Size(sample.WorkingSet);
                Managed = Size(sample.ManagedBytes);
                Allocation = Size(sample.AllocatedPerSecond) + "/s";
                Collections = $"{sample.Gen0} / {sample.Gen1} / {sample.Gen2}";
                Frozen = baseline;
                Status = $"{(baseline ? "基线已定格" : "实时")} · {DateTime.Now:HH:mm:ss} · 采样 {sample.Seconds:0.00} 秒";
                if (baseline)
                    ActionLabel = "恢复实时";
                HasSample = true;
            } while (!baseline);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
        } finally {
            if (_run == source)
                _run = null;
            source.Dispose();
        }
    }

    DisplayMetrics[] EnsureCapacity() {
        int count = _desktop.Displays.Count;
        if (_metrics.Length != count) {
            _metrics = new DisplayMetrics[count];
            var rows = new DisplayDiagnostics[count];
            for (int i = 0; i < rows.Length; i++)
                rows[i] = new DisplayDiagnostics();
            Screens = rows;
        }
        return _metrics;
    }

    void ReadScreens(DesktopSampler sampler) {
        var displays = _desktop.Displays;
        var producers = sampler.Sample(displays, EnsureCapacity());
        Players = $"活跃 {producers.ActivePlayers} / 共 {producers.Players} 个实例 · GPU 输出 {producers.GpuOutputs}";
        Decoders = producers.DecoderSummary;
        Updates = Rate(producers.UpdatesPerSecond);
        Skipped = Rate(producers.SkippedPerSecond);
        Published = Rate(producers.PublishedPerSecond);
        SoftwareRate = Rate(producers.SoftwareBytesPerSecond / 1048576);
        for (int i = 0; i < displays.Count; i++)
            Screens[i].Update(displays[i], _metrics[i]);
    }

    static string Rate(double? value) => value.HasValue ? $"{value:0.0}" : "—";
    static string Percent(double? value) => value.HasValue ? $"{value:0.00}%" : "不可用";
    static string Size(double bytes) => bytes < 1048576 ? $"{bytes / 1024:0.0} KiB" : $"{bytes / 1048576:0.0} MiB";

    internal string Report() {
        var text = new StringBuilder().AppendLine($"Desuwa · {Status}")
            .AppendLine($"{Environment.OSVersion} · {Environment.ProcessorCount} 个逻辑处理器 · .NET {Environment.Version}")
            .AppendLine($"进程 CPU {Cpu} · GPU 最忙引擎 {Gpu} · GPU 视频解码 {Decode}")
            .AppendLine($"工作集 {Memory} · 托管堆 {Managed} · 托管分配 {Allocation} · GC 0/1/2 代 {Collections}")
            .AppendLine($"全桌面视频播放器（共享实例仅计一次）· {Players}")
            .AppendLine($"实际解码器 / 最近输出 · {Decoders}")
            .AppendLine($"画面更新 {Updates} 次/秒 · 跳过绘制 {Skipped} 帧/秒 · 发布 {Published} 帧/秒 · 软件输出 {SoftwareRate} MiB/s");
        foreach (var row in Screens) {
            text.AppendLine($"{row.Title} · {row.State}").AppendLine(row.Configuration);
            if (row.Mounted)
                text.AppendLine($"场景更新 {row.Rate} · {row.Video}");
        }
        return text.ToString();
    }
}

public sealed partial class DisplayDiagnostics : ViewModelBase {
    [ObservableProperty] public partial string Title { get; private set; } = "";
    [ObservableProperty] public partial string State { get; private set; } = "";
    [ObservableProperty] public partial string Configuration { get; private set; } = "";
    [ObservableProperty] public partial bool Mounted { get; private set; }
    [ObservableProperty] public partial string Rate { get; private set; } = "";
    [ObservableProperty] public partial string Video { get; private set; } = "";

    internal void Update(DisplayInfo display, DisplayMetrics metrics) {
        Mounted = metrics.Scene != null;
        Title = $"显示器 {display.Number} · {metrics.Scene ?? display.Name}";
        var target = display.EffectiveTargetFps switch {
            FrameRateLimits.VSync => "垂直同步",
            FrameRateLimits.Unlimited => "不限帧",
            var fps => $"上限 {fps} FPS"
        };
        var mode = $"{display.Width} × {display.Height} · {display.RefreshRateHz:0.#} Hz";
        if (!Mounted) {
            Configuration = mode;
            State = display.StatusText;
            return;
        }
        var sharing = metrics.SharedBy > 1 ? $"{metrics.SharedBy} 屏共享" : "独立场景";
        Configuration = $"{mode} · {target} · {sharing}";
        State = metrics.Pause switch {
            PauseReason.Fullscreen => "暂停 · 全屏遮挡",
            PauseReason.Maximized => "暂停 · 窗口最大化",
            PauseReason.Screensaver => "暂停 · 屏幕保护",
            PauseReason.DesktopUnavailable => "暂停 · 锁屏或桌面不可用",
            _ when !metrics.Running && display.StatusText == "运行中" => "按需更新",
            _ => display.StatusText
        };
        Rate = metrics.Updates is { } updates ? $"{updates:0.0} FPS" : "—";
        if (metrics.Videos == 0) {
            Video = "无视频";
            return;
        }
        var rate = metrics.VideoFrames is { } frames ? $"{frames:0.0} 帧/秒" : "—";
        Video = $"视频就绪 {metrics.Ready}/{metrics.Videos} · 本屏交付 {rate}";
        if (metrics.Errors > 0)
            Video += $" · {metrics.Errors} 路异常";
    }
}
