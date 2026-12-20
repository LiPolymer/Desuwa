using Avalonia.Controls;

namespace Desuwa.Editor;

internal sealed partial class InspectorSectionView : UserControl {
    public InspectorSectionView() => InitializeComponent();

    internal void SetContent(string title, Control view, Control? driverButton = null) {
        Caption.Text = title;
        DriverHost.Child = driverButton;
        DriverHost.IsVisible = driverButton != null;
        Body.Child = view;
    }
}
