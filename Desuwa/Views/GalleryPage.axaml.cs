using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Desuwa.ViewModels;

namespace Desuwa.Views;

public partial class GalleryPage : UserControl {
    public GalleryPage() => InitializeComponent();

    protected override void OnLoaded(RoutedEventArgs e) {
        base.OnLoaded(e);
        if (DataContext is GalleryViewModel vm) {
            vm.SetGalleryVisible(true);
            vm.UpdateViewportWidth(Bounds.Width);
        }
    }

    protected override void OnUnloaded(RoutedEventArgs e) {
        base.OnUnloaded(e);
        if (DataContext is GalleryViewModel vm) {
            vm.IsDragOver = false;
            vm.SetGalleryVisible(false);
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e) {
        base.OnSizeChanged(e);
        if (DataContext is GalleryViewModel vm)
            vm.UpdateViewportWidth(e.NewSize.Width);
    }

    void OnCardPointerPressed(object? sender, PointerPressedEventArgs e) {
        if (sender is not Control { DataContext: ScenePresetItemViewModel item } ||
            DataContext is not GalleryViewModel vm)
            return;

        if (e.Source is Visual source && source.FindAncestorOfType<Button>() != null)
            return;

        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed) {
            vm.SelectPresetCommand.Execute(item);
            return;
        }
        if (!props.IsLeftButtonPressed)
            return;

        vm.SelectPresetCommand.Execute(item);
        if (e.ClickCount == 2) {
            e.Handled = true;
            vm.ApplyOrEditCommand.Execute(item);
        }
    }
}
