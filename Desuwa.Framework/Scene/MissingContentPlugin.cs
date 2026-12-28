using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Layout;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Scene;

internal interface IMissingModel {
    string OriginalType { get; set; }
}

internal class MissingElement : Element, IMissingModel {
    public string OriginalType { get; set; } = string.Empty;
}

internal sealed class MissingContainer : MissingElement, IContainer {
    public MissingContainer() => Children = new ElementCollection(this);
    public ElementCollection Children { get; }
    public Arrangement Arrangement { get; set => SetProperty(ref field, value); } = null!;
}

internal sealed class MissingModifier : Modifier, IMissingModel {
    public MissingModifier() => IsEnabled = false;
    public string OriginalType { get; set; } = string.Empty;
    internal bool OriginalEnabled { get; set; }
}

internal sealed class MissingPlacement : Placement;

internal sealed class MissingArrangement : Arrangement<MissingPlacement>, IMissingModel {
    public string OriginalType { get; set; } = string.Empty;
}

// Recovery entries are render-only. Their internal registration IDs never enter a document.
internal static class MissingContentView {
    internal static Control Container(MissingContainer item) => new Grid {
        Children = { new ArrangementHost(), Label(item) }
    };

    internal static Control Label(MissingElement item) => new Border {
        Background = Brushes.DimGray,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 6),
        Child = new TextBlock { Text = $"缺少组件 · {item.OriginalType}", Foreground = Brushes.White }
    };

    internal static IArrangementPresenter CreatePresenter() => new StackedPreview();

    sealed class StackedPreview : IArrangementPresenter {
        public Panel Panel { get; } = new StackPanel { Spacing = 8 };
        public void Attach(ElementHost child) => child.HorizontalAlignment = HorizontalAlignment.Left;
        public void Detach(ElementHost child) => child.ClearValue(Layoutable.HorizontalAlignmentProperty);
        public void Dispose() {
            foreach (ElementHost child in Panel.Children)
                Detach(child);
        }
    }
}
