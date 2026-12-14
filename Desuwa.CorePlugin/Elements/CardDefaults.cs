using Avalonia.Media;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements;

internal static class CardDefaults {
    static readonly AcrylicSpec Background = new(Colors.White, 0.6, 0.5, Color.FromArgb(192, 255, 255, 255));
    static readonly SolidSpec Foreground = new(Color.FromRgb(32, 32, 32));

    internal static T Apply<T>(T element, double horizontal, double vertical) where T : Element, ITextElement {
        element.Modifiers.Add(new BackgroundModifier { Brush = Background });
        element.Modifiers.Add(new PaddingModifier { Left = horizontal, Top = vertical, Right = horizontal, Bottom = vertical });
        element.Modifiers.Add(new TypographyModifier { Foreground = Foreground });
        return element;
    }
}
