using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Container;

internal static class ContainerView {
    internal static Control Create(ContainerElement model, ElementContext context) {
        var content = new ArrangementHost();
        // Keep child hosts mounted before the scroll template is applied, including
        // when the editor synchronously inserts a new nested container.
        content.SetValue(ElementHost.ContextProperty, context);
        var viewport = new ScrollViewer {
            Content = content, Background = Brushes.Transparent,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };
        if (context.Parent != null) {
            viewport.DataContext = model;
            viewport.Bind(Layoutable.WidthProperty, new Binding(nameof(ContainerElement.Width)));
            viewport.Bind(Layoutable.HeightProperty, new Binding(nameof(ContainerElement.Height)));
        }
        return viewport;
    }
}
