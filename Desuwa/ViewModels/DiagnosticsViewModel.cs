using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Plugins;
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
    [ObservableProperty] public partial IReadOnlyList<DiagnosticsSectionViewModel> PluginSections { get; private set; } = [];
    [ObservableProperty] public partial DisplayDiagnostics[] Screens { get; private set; } = [];

    [ObservableProperty] public partial bool ShowingLogs { get; set; }
    internal LogViewModel Logs { get; }

    public IExperienceSettings Experience { get; }

    internal DiagnosticsViewModel(DesktopService desktop, RollingFileLoggerProvider provider, IExperienceSettings experience) {
        _desktop = desktop;
        Experience = experience;
        Logs = new(provider, experience);
    }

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
            _collecting = false;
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
        PluginSections = [];
        _ = SampleAsync(_run, baseline);
    }

    async Task SampleAsync(CancellationTokenSource source, bool baseline) {
        var token = source.Token;
        using var sampler = _desktop.CreateSampler();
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
            if (_run == source) {
                _run = null;
                _collecting = false;
            }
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
        var contributions = sampler.Sample(displays, EnsureCapacity());
        UpdateSections(contributions);
        for (int i = 0; i < displays.Count; i++)
            Screens[i].Update(displays[i], _metrics[i]);
    }

    void UpdateSections(IReadOnlyList<DiagnosticsContribution> contributions) {
        if (contributions.Count == 0) {
            if (PluginSections.Count != 0)
                PluginSections = [];
            return;
        }

        bool sameShape = PluginSections.Count == contributions.Count;
        for (int i = 0; sameShape && i < contributions.Count; i++)
            sameShape = string.Equals(PluginSections[i].Title, contributions[i].Title, StringComparison.Ordinal);

        if (sameShape) {
            for (int i = 0; i < contributions.Count; i++)
                PluginSections[i].Update(contributions[i]);
            return;
        }

        var sections = new DiagnosticsSectionViewModel[contributions.Count];
        for (int i = 0; i < contributions.Count; i++) {
            var section = new DiagnosticsSectionViewModel();
            section.Update(contributions[i]);
            sections[i] = section;
        }
        PluginSections = sections;
    }

    static string Percent(double? value) => value.HasValue ? $"{value:0.00}%" : "不可用";
    static string Size(double bytes) => bytes < 1048576 ? $"{bytes / 1024:0.0} KiB" : $"{bytes / 1048576:0.0} MiB";

    internal string Report() {
        var text = new StringBuilder().AppendLine($"Desuwa · {Status}")
            .AppendLine($"{Environment.OSVersion} · {Environment.ProcessorCount} 个逻辑处理器 · .NET {Environment.Version}")
            .AppendLine($"进程 CPU {Cpu} · GPU 最忙引擎 {Gpu} · GPU 视频解码 {Decode}")
            .AppendLine($"工作集 {Memory} · 托管堆 {Managed} · 托管分配 {Allocation} · GC 0/1/2 代 {Collections}");
        foreach (var section in PluginSections) {
            text.Append(section.Title);
            if (!string.IsNullOrEmpty(section.HeaderSummary))
                text.Append(" · ").Append(section.HeaderSummary);
            text.AppendLine();
            if (section.Metrics.Count > 0)
                text.AppendLine(string.Join(" · ", section.Metrics.Select(static m => $"{m.Label} {m.Value}")));
            foreach (var detail in section.Details)
                text.AppendLine(detail.Text);
        }
        foreach (var row in Screens) {
            text.AppendLine($"{row.Title} · {row.State}").AppendLine(row.Configuration);
            if (row.Mounted) {
                text.Append($"场景更新 {row.Rate}");
                if (!string.IsNullOrEmpty(row.Details))
                    text.Append(" · ").Append(row.Details);
                text.AppendLine();
            }
        }
        return text.ToString();
    }
}

public sealed partial class DiagnosticsSectionViewModel : ViewModelBase {
    [ObservableProperty] public partial string Title { get; private set; } = "";
    [ObservableProperty] public partial string? HeaderSummary { get; private set; }
    [ObservableProperty] public partial bool HasMetrics { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<DiagnosticsMetricViewModel> Metrics { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<DiagnosticsDetailViewModel> Details { get; private set; } = [];

    internal void Update(DiagnosticsContribution contribution) {
        Title = contribution.Title;
        HeaderSummary = contribution.HeaderSummary;
        HasMetrics = contribution.Metrics.Count > 0;

        if (Metrics.Count == contribution.Metrics.Count) {
            for (int i = 0; i < contribution.Metrics.Count; i++)
                Metrics[i].Update(contribution.Metrics[i]);
        } else {
            var metrics = new DiagnosticsMetricViewModel[contribution.Metrics.Count];
            for (int i = 0; i < metrics.Length; i++) {
                var item = new DiagnosticsMetricViewModel();
                item.Update(contribution.Metrics[i]);
                metrics[i] = item;
            }
            Metrics = metrics;
        }

        if (Details.Count == contribution.Details.Count) {
            for (int i = 0; i < contribution.Details.Count; i++)
                Details[i].Text = contribution.Details[i];
        } else {
            var details = new DiagnosticsDetailViewModel[contribution.Details.Count];
            for (int i = 0; i < details.Length; i++)
                details[i] = new DiagnosticsDetailViewModel { Text = contribution.Details[i] };
            Details = details;
        }
    }
}

public sealed partial class DiagnosticsMetricViewModel : ViewModelBase {
    [ObservableProperty] public partial string Label { get; private set; } = "";
    [ObservableProperty] public partial string Value { get; private set; } = "";

    internal void Update(DiagnosticsMetric metric) {
        Label = metric.Label;
        Value = metric.Value;
    }
}

public sealed partial class DiagnosticsDetailViewModel : ViewModelBase {
    [ObservableProperty] public partial string Text { get; set; } = "";
}

public sealed partial class DisplayDiagnostics : ViewModelBase {
    [ObservableProperty] public partial string Title { get; private set; } = "";
    [ObservableProperty] public partial string State { get; private set; } = "";
    [ObservableProperty] public partial string Configuration { get; private set; } = "";
    [ObservableProperty] public partial bool Mounted { get; private set; }
    [ObservableProperty] public partial string Rate { get; private set; } = "";
    [ObservableProperty] public partial string Details { get; private set; } = "";

    internal void Update(DisplayInfo display, DisplayMetrics metrics) {
        Mounted = metrics.Scene != null;
        Title = $"显示器 {display.Number} · {metrics.Scene ?? display.Name}";
        var target = display.EffectiveTargetFps switch {
            FrameRateLimits.VSync => "垂直同步",
            FrameRateLimits.Unlimited => "无限制",
            var fps => $"上限 {fps} FPS"
        };
        var mode = $"{display.Width} × {display.Height} · {display.RefreshRateHz:0.#} Hz";
        if (!Mounted) {
            Configuration = mode;
            State = display.StatusText;
            Rate = "";
            Details = "";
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
        Details = metrics.Details ?? "";
    }
}
