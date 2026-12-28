using System;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using Avalonia.VisualTree;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Desuwa.Services;
using Desuwa.ViewModels;

namespace Desuwa.Views;

public partial class LogPanel : UserControl {
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    LogViewModel? _model;
    bool _scrollQueued;

    public LogPanel() {
        DataContext = null;
        InitializeComponent();
        _timer.Tick += (_, _) => _model?.Refresh();
        Entries.TemplateApplied += (_, _) => {
            var viewer = Entries.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (viewer != null) viewer.ScrollChanged += OnScrollChanged;
        };
    }

    internal void SetActive(LogViewModel? model) {
        if (_model == model) return;
        _timer.Stop();
        if (_model != null) {
            _model.Rows.CollectionChanged -= OnRowsChanged;
            _model.SetVisible(false);
        }
        _model = model;
        if (model == null) return;
        model.Rows.CollectionChanged += OnRowsChanged;
        model.SetVisible(true);
        _timer.Start();
        QueueScroll();
    }

    void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueScroll();

    void QueueScroll() {
        if (_scrollQueued || _model is not { Follow: true }) return;
        _scrollQueued = true;
        Dispatcher.UIThread.Post(() => {
            _scrollQueued = false;
            if (_model is { Follow: true, HasRows: true } model) Entries.ScrollIntoView(model.Rows.Count - 1);
        }, DispatcherPriority.Loaded);
    }

    void OnScrollChanged(object? sender, ScrollChangedEventArgs e) {
        if (_model != null && e.OffsetDelta.Y < 0 && sender is ScrollViewer viewer &&
            viewer.Offset.Y + viewer.Viewport.Height < viewer.Extent.Height - 1)
            _model.Follow = false;
    }

    void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) {
        if (_model == null || Entries.SelectedItem == null) return;
        _model.Follow = false;
        Dispatcher.UIThread.Post(() => {
            if (Entries.SelectedIndex >= 0) Entries.ContainerFromIndex(Entries.SelectedIndex)?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    void TogglePause(object? sender, RoutedEventArgs e) {
        if (_model == null) return;
        _model.Paused = !_model.Paused;
        if (!_model.Paused) ResumeFollow(sender, e);
    }

    void ResumeFollow(object? sender, RoutedEventArgs e) {
        if (_model == null) return;
        Entries.SelectedItem = null;
        _model.Follow = true;
        QueueScroll();
    }

    async void Copy(object? sender, RoutedEventArgs e) {
        if (_model is not { } model || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try {
            var row = (sender as Button)?.DataContext as LogEntry;
            await clipboard.SetTextAsync(row?.Line ?? model.CopyText());
            model.Status = "已复制原始日志";
        } catch (Exception ex) when (ex is COMException or InvalidOperationException) {
            model.Status = "无法写入剪贴板";
        }
    }

    async void Export(object? sender, RoutedEventArgs e) {
        if (_model is not { } model || TopLevel.GetTopLevel(this) is not { } owner) return;
        var snapshot = model.CopyText();
        try {
            using var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
                Title = "导出脱敏日志", DefaultExtension = "log",
                SuggestedFileName = $"desuwa-{DateTime.Now:yyyyMMdd-HHmmss}.log",
                FileTypeChoices = [new FilePickerFileType("日志文件") { Patterns = ["*.log"] }]
            });
            if (file == null) return;
            string text = await Task.Run(() => LogViewModel.Scrub(snapshot));
            await using (var stream = await file.OpenWriteAsync()) {
                if (stream.CanSeek) stream.SetLength(0);
                await using var writer = new StreamWriter(stream);
                await writer.WriteAsync(text);
            }
            model.Status = "已脱敏导出，分享前请检查内容";
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidOperationException or NotSupportedException) {
            model.Status = $"导出失败：{ex.Message}";
        }
    }

    void OpenFolder(object? sender, RoutedEventArgs e) => CrashReporter.OpenLogDirectory();
}
