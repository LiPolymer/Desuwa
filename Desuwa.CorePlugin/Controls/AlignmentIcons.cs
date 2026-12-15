using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Controls;

internal static class AlignmentIcons {
    internal static Control HorizontalLeft() => Icon(FASymbol.AlignLeft);
    internal static Control HorizontalCenter() => Icon(FASymbol.AlignCenter);
    internal static Control HorizontalRight() => Icon(FASymbol.AlignRight);
    internal static Control HorizontalStretch() => Icon(FASymbol.AlignJustified);
    internal static Control VerticalTop() => Icon(FASymbol.AlignLeft, 90);
    internal static Control VerticalCenter() => Icon(FASymbol.AlignCenter, 90);
    internal static Control VerticalBottom() => Icon(FASymbol.AlignRight, 90);
    internal static Control VerticalStretch() => Icon(FASymbol.AlignJustified, 90);

    static FASymbolIcon Icon(FASymbol symbol, double angle = 0) => new() {
        Symbol = symbol, FontSize = 16, Width = 16, Height = 16,
        RenderTransform = angle == 0 ? null : new RotateTransform(angle),
        RenderTransformOrigin = RelativePoint.Center, IsHitTestVisible = false
    };
}
