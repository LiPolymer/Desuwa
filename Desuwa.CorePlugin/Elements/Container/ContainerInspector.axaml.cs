using Avalonia.Controls;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Container;

public partial class ContainerInspector : UserControl, IInspector<ContainerElement> {
    public ContainerInspector() => InitializeComponent();

    public void Mount(ContainerElement target, InspectorContext context) {
        DesktopHint.IsVisible = target.Parent == null;
        Dimensions.IsVisible = !DesktopHint.IsVisible;
    }

    public void Unmount() => DataContext = null;
}
