using System;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Desuwa.Services;
using Desuwa.ViewModels;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Views;

public partial class DiagnosticsPage : UserControl {
    Window? _window;
    DiagnosticsViewModel? _model;

    public DiagnosticsPage() {
        InitializeComponent();
        DataContextChanged += (_, _) => {
            if (DataContext is DiagnosticsViewModel model) {
                LogPanel.DataContext = model.Logs;
                Tabs.SelectedItem = model.ShowingLogs ? LogsTab : PerformanceTab;
            }
            UpdateSampling();
        };
    }

    void OnTabChanged(object? sender, FANavigationViewSelectionChangedEventArgs e) {
        if (DataContext is DiagnosticsViewModel model && e.SelectedItem != null) {
            model.ShowingLogs = e.SelectedItem == LogsTab;
            UpdateSampling();
        }
    }

    protected override void OnLoaded(RoutedEventArgs e) {
        base.OnLoaded(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window != null)
            _window.PropertyChanged += OnWindowChanged;
        if (DataContext is DiagnosticsViewModel model)
            Tabs.SelectedItem = model.ShowingLogs ? LogsTab : PerformanceTab;
        UpdateSampling();
    }

    protected override void OnUnloaded(RoutedEventArgs e) {
        if (_window != null)
            _window.PropertyChanged -= OnWindowChanged;
        _window = null;
        UpdateSampling();
        base.OnUnloaded(e);
    }

    void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        if (e.Property == IsVisibleProperty || e.Property == Window.WindowStateProperty)
            UpdateSampling();
    }

    void UpdateSampling() {
        var next = _window is { IsVisible: true, WindowState: not WindowState.Minimized }
            ? DataContext as DiagnosticsViewModel : null;
        if (_model != next) {
            CopyStatus.Text = string.Empty;
            _model?.SetVisible(false);
            _model = next;
        }
        _model?.SetVisible(!_model.ShowingLogs);
        LogPanel.SetActive(_model is { ShowingLogs: true } ? _model.Logs : null);
    }

    void SendTestEvent(object? sender, RoutedEventArgs e) {
        var id = Telemetry.CaptureTest();
        TelemetryStatus.Text = id != null
            ? $"已上报测试事件 · {DateTime.Now:HH:mm:ss} · 事件 ID：{id}"
            : "遥测未启用或上报失败，请查看调试输出。";
    }

    // Thrown from a click handler on purpose: it must reach the dispatcher's unhandled-exception path.
    void ThrowUiException(object? sender, RoutedEventArgs e) =>
        throw new InvalidOperationException("Desuwa diagnostics: manual UI-thread test exception");

    async void ThrowFatalException(object? sender, RoutedEventArgs e) {
        var confirmed = await new FAContentDialog {
            Title = "触发致命崩溃？",
            Content = "将在后台线程抛出未处理异常，Desuwa 会立即退出，并由新进程显示崩溃页。桌面壁纸会中断，已保存的场景不受影响。",
            PrimaryButtonText = "触发崩溃", CloseButtonText = "取消", DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this) as Window ?? throw new InvalidOperationException()) == FAContentDialogResult.Primary;
        if (confirmed)
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
                throw new InvalidOperationException("Desuwa diagnostics: manual fatal test exception"), null);
    }

    async void CopyReport(object? sender, RoutedEventArgs e) {
        if (_model is not { HasSample: true } model || _window?.Clipboard is not { } clipboard)
            return;
        try {
            await clipboard.SetTextAsync(model.Report());
            CopyStatus.Text = $"已复制 · {DateTime.Now:HH:mm:ss}";
        } catch (Exception ex) when (ex is COMException or InvalidOperationException) {
            CopyStatus.Text = "无法写入剪贴板";
        }
    }
}
