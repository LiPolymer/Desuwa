using Avalonia.Controls;
using Avalonia.Interactivity;
using Desuwa.ViewModels;

namespace Desuwa.Views;

public partial class HomePage : UserControl {
    public HomePage() => InitializeComponent();

    protected override void OnLoaded(RoutedEventArgs e) {
        base.OnLoaded(e);
        if (DataContext is HomeViewModel vm)
            vm.RefreshLibrary();
    }
}
