using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Arrangements;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Container;

internal sealed class ContainerView : ScrollViewer {
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    internal static Control Create(ContainerElement _, ElementContext context) {
        var content = new ArrangementHost();
        // Keep child hosts mounted before the scroll template is applied, including
        // when the editor synchronously inserts a new nested container.
        content.SetValue(ElementHost.ContextProperty, context);
        return new ContainerView {
            Content = content, Background = Brushes.Transparent,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };
    }

    protected override Size MeasureOverride(Size availableSize) {
        var viewport = Layouts.Viewport(availableSize, new Size(448, 320));
        base.MeasureOverride(viewport);
        return viewport;
    }
}
