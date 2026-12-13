using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Desuwa.ViewModels;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Windowing;

namespace Desuwa.Views;

public partial class MainWindow : FAAppWindow {
    public MainWindow() {
        InitializeComponent();
        TitleBar.ExtendsContentIntoTitleBar = true;
        TitleBar.Height = 44;
        Navigation.SelectedItem = HomeItem;
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragEnterHandler(this, OnDragOver);
        DragDrop.AddDragOverHandler(this, OnDragOver);
        DragDrop.AddDropHandler(this, OnDrop);
    }

    void OnDragOver(object? sender, DragEventArgs e) {
        e.Handled = true;
        e.DragEffects = DataContext is MainViewModel { Gallery.IsBusy: false } && e.DataTransfer.Contains(DataFormat.File)
            ? e.DragEffects & DragDropEffects.Copy : DragDropEffects.None;
    }

    async void OnDrop(object? sender, DragEventArgs e) {
        OnDragOver(sender, e);
        if (e.DragEffects == DragDropEffects.None || DataContext is not MainViewModel model)
            return;
        // The transfer belongs to the drag source and expires when this event returns.
        var paths = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath() ?? "").ToArray() ?? [];
        Navigation.SelectedItem = GalleryItem;
        await model.Gallery.DropAsync(paths);
    }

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
        if (DataContext is MainViewModel model) {
            model.CurrentPage = e.SelectedItem == SettingsItem ? model.Settings
                : e.SelectedItem == GalleryItem ? model.Gallery
                : model.Home;
        }
    }
}
