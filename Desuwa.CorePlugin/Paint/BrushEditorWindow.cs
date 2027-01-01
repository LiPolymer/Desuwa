using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Paint;

public sealed class BrushEditorWindow : FloatingToolWindow {
    internal TextBlock ModeName { get; } = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };

    public BrushEditorWindow() {
        Heading = "画刷";
        Width = 380;
        MaxHeight = 620;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ModeName.Bind(TextBlock.ForegroundProperty, ModeName.GetResourceObservable("TextFillColorSecondaryBrush"));
        HeaderDetail = ModeName;
    }
}
