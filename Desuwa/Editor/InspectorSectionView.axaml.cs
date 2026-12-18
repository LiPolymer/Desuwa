using Avalonia.Controls;

namespace Desuwa.Editor;

internal sealed partial class InspectorSectionView : UserControl {
    public InspectorSectionView() => InitializeComponent();

    internal void SetContent(string title, Control view) {
        Caption.Text = title;
        Body.Child = view;
    }
}
