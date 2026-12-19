using System.Linq;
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
        Navigation.Loaded += OnNavigationLoaded;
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
        bool assets = model.CurrentPage == model.Assets;
        bool busy = assets ? model.Assets.IsBusy : model.Gallery.IsBusy;
        e.DragEffects = !busy && e.DataTransfer.Contains(DataFormat.File)
            ? e.DragEffects & DragDropEffects.Copy : DragDropEffects.None;
        model.Assets.IsDragOver = assets && e.DragEffects != DragDropEffects.None;
        model.Gallery.IsDragOver = !assets && e.DragEffects != DragDropEffects.None;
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
        // The transfer belongs to the drag source and expires when this event returns.
        var paths = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath() ?? "").ToArray() ?? [];
        if (model.CurrentPage == model.Assets) {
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

    void OnNavigationLoaded(object? sender, RoutedEventArgs e) {
        Navigation.Loaded -= OnNavigationLoaded;
        Navigation.IsPaneOpen = false;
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
