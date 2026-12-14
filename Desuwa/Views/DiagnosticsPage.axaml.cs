using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Desuwa.ViewModels;

namespace Desuwa.Views;

public partial class DiagnosticsPage : UserControl {
    Window? _window;
    DiagnosticsViewModel? _model;

    public DiagnosticsPage() {
        InitializeComponent();
        DataContextChanged += (_, _) => UpdateSampling();
    }

    protected override void OnLoaded(RoutedEventArgs e) {
        base.OnLoaded(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window != null)
            _window.PropertyChanged += OnWindowChanged;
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
        if (_model == next)
            return;
        _model?.SetVisible(false);
        _model = next;
        _model?.SetVisible(true);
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
