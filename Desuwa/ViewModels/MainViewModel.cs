using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Coup;
using DesktopPixelPoint = Desuwa.Coup.PixelPoint;

namespace Desuwa.ViewModels;

public partial class MainViewModel : ViewModelBase {
    const int EventLogLimit = 8;
    internal const string NoUnderlayScreenPosition = "屏幕 (px)   —";
    const string NoUnderlayLocalPosition = "本屏 (DIP)  —";
    readonly ObservableCollection<string> _eventLog = [];

    [ObservableProperty] public partial string ImeText { get; set; } = string.Empty;
    [ObservableProperty] public partial string ModeText { get; private set; } = "—";
    [ObservableProperty] public partial string CompositionText { get; private set; } = "—";
    [ObservableProperty] public partial string MonitorText { get; private set; } = "—";
    [ObservableProperty] public partial string TreeText { get; private set; } = "—";
    [ObservableProperty] public partial string ProgmanChildrenText { get; private set; } = "—";
    [ObservableProperty] public partial string HotKeyText { get; private set; } = "Ctrl+Shift+Alt+D  ·  等待注册结果";
    [ObservableProperty] public partial string StatusText { get; private set; } = "等待宿主发布状态";
    [ObservableProperty] public partial string AttachText { get; private set; } = "未执行挂载";
    [ObservableProperty] public partial Thickness WorkAreaMargin { get; private set; }
    [ObservableProperty] public partial bool IsTransparencyEnabled { get; private set; }
    [ObservableProperty] public partial bool ClearBackdrop { get; set; }
    [ObservableProperty] public partial string ActualTransparencyText { get; set; } = "—";
    [ObservableProperty] public partial bool IsUnderlayPointerObserverEnabled { get; set; }
    [ObservableProperty] public partial bool HideDesktopIcons { get; set; }
    [ObservableProperty] public partial string UnderlayScreenPositionText { get; private set; } = NoUnderlayScreenPosition;
    [ObservableProperty] public partial string UnderlayLocalPositionText { get; private set; } = NoUnderlayLocalPosition;
    [ObservableProperty] public partial long UnderlayWheelTotal { get; private set; }
    [ObservableProperty] public partial Point UnderlayPointerPosition { get; private set; }
    [ObservableProperty] public partial bool IsUnderlayPointerHere { get; private set; }

    public Action? TakeoverRequested { get; set; }
    public Action? UnderlayRequested { get; set; }
    public Action? DetachRequested { get; set; }
    public Action? ProbeRequested { get; set; }
    public Action? ExitRequested { get; set; }

    public IReadOnlyList<string> EventLog { get => _eventLog; }

    internal Point DragPosition { get; set; } = new(552, 144);
    internal Action<bool>? UnderlayPointerObserverChanged { get; init; }
    internal Action<bool>? HideDesktopIconsChanged { get; init; }

    partial void OnIsUnderlayPointerObserverEnabledChanged(bool value) =>
        UnderlayPointerObserverChanged?.Invoke(value);

    partial void OnHideDesktopIconsChanged(bool value) =>
        HideDesktopIconsChanged?.Invoke(value);

    internal void UpdateUnderlayPointer(MonitorInfo monitor, DesktopPixelPoint? pointer, string screenPosition, long wheelTotal) {
        UnderlayScreenPositionText = screenPosition;
        UnderlayWheelTotal = wheelTotal;

        var bounds = monitor.MonitorBounds;
        if (pointer is not { } point || point.X < bounds.Left || point.X >= bounds.Right
            || point.Y < bounds.Top || point.Y >= bounds.Bottom) {
            IsUnderlayPointerHere = false;
            UnderlayLocalPositionText = NoUnderlayLocalPosition;
            return;
        }

        Point local = new((point.X - bounds.Left) / monitor.DpiScale, (point.Y - bounds.Top) / monitor.DpiScale);
        if (!IsUnderlayPointerHere || UnderlayPointerPosition != local) {
            UnderlayPointerPosition = local;
            UnderlayLocalPositionText = $"本屏 (DIP)  X {local.X:0.0}, Y {local.Y:0.0}";
        }
        IsUnderlayPointerHere = true;
    }

    public void UpdateDiagnostics(MonitorInfo monitor, CoupMode mode, DesktopTreeSnapshot tree, bool hotKeyRegistered,
        string status, AttachResult? attachResult, IReadOnlyList<ChildWindowInfo> progmanChildren,
        bool enableTransparency, string compositionLabel) {
        PixelInsets insets = monitor.WorkAreaInsets;
        double scale = monitor.DpiScale;
        WorkAreaMargin = new Thickness(insets.Left / scale, insets.Top / scale, insets.Right / scale, insets.Bottom / scale);

        IsTransparencyEnabled = enableTransparency;
        ModeText = mode.ToString();
        CompositionText = $"--transparent: {(enableTransparency ? "开" : "关")}  ·  {compositionLabel}";
        MonitorText = $"""
            MonitorId   {Hex(monitor.MonitorId)}
            设备        {monitor.DeviceName}  ·  {(monitor.IsPrimary ? "主显示器" : "副显示器")}
            物理分辨率  {monitor.MonitorBounds.Width} × {monitor.MonitorBounds.Height} px
            DPI 缩放   {scale:G}×
            边距 (px)   左 {insets.Left} / 上 {insets.Top} / 右 {insets.Right} / 下 {insets.Bottom}
            """;
        TreeText = $"""
            {tree.TopologyKind}
            Progman             {Hex(tree.ProgmanHwnd)}
            DefViewHost         {Hex(tree.DefViewHostHwnd)}
            SHELLDLL_DefView    {Hex(tree.ShellDefViewHwnd)}
            WorkerW             {Hex(tree.WorkerWHwnd)}
            """;
        ProgmanChildrenText = FormatChildren(progmanChildren);
        HotKeyText = $"Ctrl+Shift+Alt+D  ·  {(hotKeyRegistered ? "已注册" : "未注册")}";
        StatusText = status;
        if (attachResult is { } result)
            AttachText = FormatAttachResult(result);

        if (_eventLog.Count == EventLogLimit)
            _eventLog.RemoveAt(EventLogLimit - 1);
        _eventLog.Insert(0, $"{DateTime.Now:HH:mm:ss}  {mode} / {tree.TopologyKind}\n{status}");
    }

    static string FormatChildren(IReadOnlyList<ChildWindowInfo> children) {
        if (children.Count == 0)
            return "(无直接子窗)";

        var sb = new StringBuilder();
        for (int i = 0; i < children.Count; i++) {
            ChildWindowInfo c = children[i];
            if (i > 0)
                sb.Append('\n');
            var flags = new List<string>(5);
            if (c.IsChild) flags.Add("CHILD");
            if (c.IsLayered) flags.Add("LAYERED");
            if (c.IsNoRedirectionBitmap) flags.Add("NOREDIR");
            if (c.IsToolWindow) flags.Add("TOOL");
            if (c.IsTransparent) flags.Add("TRANSP");
            string flagText = flags.Count > 0 ? string.Join(',', flags) : "-";
            sb.Append($"[{i}] {Hex(c.Hwnd)} [{c.ClassName}] {c.ProcessName}({c.ProcessId}) vis={(c.IsVisible ? "Y" : "N")} {c.Bounds.Width}×{c.Bounds.Height} [{flagText}]");
        }

        return sb.ToString();
    }

    static string FormatAttachResult(AttachResult result) {
        string outcome = result.Succeeded ? "成功" : $"失败：{result.FailureReason}";
        string host = $"宿主 HWND  {Hex(result.HostHwnd)}";
        return result.MappedClientRect is { } rect
            ? $"{outcome}\n{host}\n客户区 (px)  X {rect.Left}, Y {rect.Top} · {rect.Width} × {rect.Height}"
            : $"{outcome}\n{host}";
    }

    static string Hex(nint value) => $"0x{(nuint)value:X}";
}