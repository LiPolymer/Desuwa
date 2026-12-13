using Avalonia.Controls;
using Avalonia.Interactivity;
using Desuwa.ViewModels;

namespace Desuwa.Views;

public partial class GalleryPage : UserControl {
    public GalleryPage() => InitializeComponent();

    protected override void OnLoaded(RoutedEventArgs e) {
        base.OnLoaded(e);
        (DataContext as GalleryViewModel)?.SetGalleryVisible(true);
    }

    protected override void OnUnloaded(RoutedEventArgs e) {
        (DataContext as GalleryViewModel)?.SetGalleryVisible(false);
        base.OnUnloaded(e);
    }
}
