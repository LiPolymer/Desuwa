using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Desuwa.ViewModels;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Windowing;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Views;

public partial class MainWindow : FAAppWindow {
    public MainWindow() {
        InitializeComponent();
        TitleBar.ExtendsContentIntoTitleBar = true;
        TitleBar.Height = 44;
        Navigation.SelectedItem = GalleryItem;
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragEnterHandler(this, OnDragOver);
        DragDrop.AddDragOverHandler(this, OnDragOver);
        DragDrop.AddDragLeaveHandler(this, OnDragLeave);
        DragDrop.AddDropHandler(this, OnDrop);
    }

    void OnDragOver(object? sender, DragEventArgs e) {
        e.Handled = true;
        if (DataContext is not MainViewModel model) {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        bool gallery = model.CurrentPage == model.Gallery;
        bool assets = model.CurrentPage == model.Assets && model.Assets.IsManagedVisible;
        if (!gallery && !assets) {
            e.DragEffects = DragDropEffects.None;
            model.Gallery.IsDragOver = model.Assets.IsDragOver = false;
            return;
        }
        bool busy = assets ? model.Assets.IsBusy : model.Gallery.IsBusy;
        e.DragEffects = !busy && e.DataTransfer.Contains(DataFormat.File)
            ? e.DragEffects & DragDropEffects.Copy : DragDropEffects.None;
        model.Assets.IsDragOver = assets && e.DragEffects != DragDropEffects.None;
        model.Gallery.IsDragOver = gallery && e.DragEffects != DragDropEffects.None;
    }

    void OnDragLeave(object? sender, DragEventArgs e) {
        if (DataContext is MainViewModel model)
            model.Gallery.IsDragOver = model.Assets.IsDragOver = false;
    }

    async void OnDrop(object? sender, DragEventArgs e) {
        OnDragOver(sender, e);
        if (DataContext is not MainViewModel model)
            return;
        model.Gallery.IsDragOver = model.Assets.IsDragOver = false;
        if (e.DragEffects == DragDropEffects.None)
            return;
        bool assets = model.CurrentPage == model.Assets && model.Assets.IsManagedVisible;
        bool gallery = model.CurrentPage == model.Gallery;
        if (!assets && !gallery)
            return;
        // The transfer belongs to the drag source and expires when this event returns.
        string[] paths;
        try {
            paths = e.DataTransfer.TryGetFiles()?
                .Select(static file => file.TryGetLocalPath())
                .Where(static path => !string.IsNullOrEmpty(path))
                .Cast<string>()
                .ToArray() ?? [];
        } catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException) {
            if (assets)
                model.Assets.ReportDropError($"无法读取拖入的文件：{ex.Message}");
            else
                model.Gallery.ReportDropError($"无法读取拖入的文件：{ex.Message}");
            return;
        }
        if (paths.Length == 0)
            return;
        if (assets) {
            await model.Assets.DropAsync(paths);
        } else {
            ShowGallery();
            await model.Gallery.DropAsync(paths);
        }
    }

    internal void ShowGallery() => Navigation.SelectedItem = GalleryItem;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty) {
            // A compositor without Mica can fall back to plain transparency.
            if (ActualTransparencyLevel == WindowTransparencyLevel.Mica)
                Background = Brushes.Transparent;
            else
                ClearValue(BackgroundProperty);
        }
    }

    void OnSelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs e) {
        UpdateIcon(GalleryItem);
        UpdateIcon(AssetsItem);
        UpdateIcon(DiagnosticsItem);
        UpdateIcon(SettingsItem);

        void UpdateIcon(FANavigationViewItem item) {
            if (item.IconSource is FluentIconSource icon)
                icon.IconVariant = item == e.SelectedItem ? IconVariant.Filled : IconVariant.Regular;
        }

        if (DataContext is MainViewModel model) {
            model.CurrentPage = e.SelectedItem == SettingsItem ? model.Settings
                : e.SelectedItem == DiagnosticsItem ? model.Diagnostics
                : e.SelectedItem == AssetsItem ? model.Assets
                : model.Gallery;
        }
    }
}
