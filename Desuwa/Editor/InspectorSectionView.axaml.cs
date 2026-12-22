using Avalonia.Controls;

namespace Desuwa.Editor;

internal sealed partial class InspectorSectionView : UserControl {
    public InspectorSectionView() => InitializeComponent();

    internal void SetContent(string title, Control view, InspectorSection section) {
        Caption.Text = title;
        section.AttachHeaderButton(TitleRow);
        Body.Child = view;
    }
}
