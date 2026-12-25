using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Desuwa.Services;

namespace Desuwa.Views;

internal enum CrashChoice { Continue, Restart, Exit }

public partial class CrashWindow : Window {
    readonly TaskCompletionSource<CrashChoice> _result = new();
    CrashRecord _record = null!;
    bool _recoverable;

    public CrashWindow() => InitializeComponent();

    // `recoverable` means the process is still alive and the user may keep working in it.
    // Otherwise this is the post-mortem page of a fresh process, after the original one died.
    internal Task<CrashChoice> ShowAsync(CrashRecord record, bool recoverable, Window? owner) {
        _record = record;
        _recoverable = recoverable;

        Heading.Text = recoverable ? "Desuwa 遇到了未处理的错误" : "Desuwa 意外退出了";
        Explanation.Text = recoverable
            ? "程序仍在运行，可以继续使用，但建议保存工作后重新启动，以免处于异常状态。"
            : "程序已经退出，错误已记录。重新启动后壁纸和已保存的场景不受影响。";
        ExceptionType.Text = record.ExceptionType;
        ExceptionMessage.Text = string.IsNullOrWhiteSpace(record.Message) ? "（没有错误信息）" : record.Message;
        Footnote.Text = (record.EventId != null
                ? $"此错误已匿名上报（事件 ID：{record.EventId}），反馈问题时请附上它。"
                : "此错误未能上报，请把报告文件发给开发者。")
            + (record.FilePath != null ? $"\n报告文件：{record.FilePath}" : string.Empty);
        Details.Text = record.ToReportText();
        ContinueButton.IsVisible = recoverable;
        ExitButton.Content = recoverable ? "退出" : "关闭";
        LogsButton.IsEnabled = true;

        if (owner != null) {
            RequestedThemeVariant = owner.ActualThemeVariant;
        } else {
            try {
                var settings = AppSettings.Load();
                RequestedThemeVariant = settings.ThemeIndex switch {
                    1 => Avalonia.Styling.ThemeVariant.Light,
                    2 => Avalonia.Styling.ThemeVariant.Dark,
                    _ => null
                };
            } catch {
                // Keep system theme fallback if settings cannot be read during crash reporting.
            }
        }
        var screen = (owner != null ? Screens.ScreenFromWindow(owner) : null) ?? Screens.Primary;
        if (screen != null && screen.Scaling > 0)
            MaxHeight = Math.Max(420, screen.WorkingArea.Height / screen.Scaling - 48);
        Closed += (_, _) => _result.TrySetResult(_recoverable ? CrashChoice.Continue : CrashChoice.Exit);
        if (owner is null)
            Show();
        else
            Show(owner);
        Activate();
        return _result.Task;
    }

    void Complete(CrashChoice choice) {
        _result.TrySetResult(choice);
        Close();
    }

    void OnContinueClick(object? sender, RoutedEventArgs e) => Complete(CrashChoice.Continue);
    void OnExitClick(object? sender, RoutedEventArgs e) => Complete(CrashChoice.Exit);
    void OnRestartClick(object? sender, RoutedEventArgs e) => Complete(CrashChoice.Restart);
    void OnLogsClick(object? sender, RoutedEventArgs e) => CrashReporter.OpenLogDirectory();

    async void OnCopyClick(object? sender, RoutedEventArgs e) {
        if (Clipboard is not { } clipboard)
            return;
        try {
            await clipboard.SetTextAsync(_record.ToReportText());
            CopyButton.Content = "已复制";
        } catch (Exception ex) when (ex is COMException or InvalidOperationException) {
            CopyButton.Content = "复制失败";
        }
    }
}
