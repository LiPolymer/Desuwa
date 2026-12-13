using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Desuwa.Framework.Runtime;

/// <summary>
/// Inherited typography overrides set by modifiers and consumed by text-capable element views.
/// Null values mean "inherit outer override or fall back to the view's own default".
/// </summary>
public static class TextStyle {
    public static readonly AttachedProperty<FontFamily?> FontFamilyProperty =
        AvaloniaProperty.RegisterAttached<Control, FontFamily?>("FontFamily", typeof(TextStyle), inherits: true);

    public static readonly AttachedProperty<double?> FontSizeProperty =
        AvaloniaProperty.RegisterAttached<Control, double?>("FontSize", typeof(TextStyle), inherits: true);

    public static readonly AttachedProperty<FontWeight?> FontWeightProperty =
        AvaloniaProperty.RegisterAttached<Control, FontWeight?>("FontWeight", typeof(TextStyle), inherits: true);

    public static readonly AttachedProperty<FontStyle?> FontStyleProperty =
        AvaloniaProperty.RegisterAttached<Control, FontStyle?>("FontStyle", typeof(TextStyle), inherits: true);

    public static readonly AttachedProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.RegisterAttached<Control, IBrush?>("Foreground", typeof(TextStyle), inherits: true);

    public static FontFamily? GetFontFamily(Control target) => target.GetValue(FontFamilyProperty);
    public static void SetFontFamily(Control target, FontFamily? value) => target.SetValue(FontFamilyProperty, value);

    public static double? GetFontSize(Control target) => target.GetValue(FontSizeProperty);
    public static void SetFontSize(Control target, double? value) => target.SetValue(FontSizeProperty, value);

    public static FontWeight? GetFontWeight(Control target) => target.GetValue(FontWeightProperty);
    public static void SetFontWeight(Control target, FontWeight? value) => target.SetValue(FontWeightProperty, value);

    public static FontStyle? GetFontStyle(Control target) => target.GetValue(FontStyleProperty);
    public static void SetFontStyle(Control target, FontStyle? value) => target.SetValue(FontStyleProperty, value);

    public static IBrush? GetForeground(Control target) => target.GetValue(ForegroundProperty);
    public static void SetForeground(Control target, IBrush? value) => target.SetValue(ForegroundProperty, value);

    public static IDisposable Bind(TextBlock target, FontFamily? defaultFontFamily = null, double? defaultFontSize = null,
        FontWeight? defaultFontWeight = null, FontStyle? defaultFontStyle = null) {
        void Apply() {
            if (GetFontFamily(target) is { } family)
                target.FontFamily = family;
            else if (defaultFontFamily is not null)
                target.FontFamily = defaultFontFamily;
            else
                target.ClearValue(TextBlock.FontFamilyProperty);

            if (GetFontSize(target) is { } size)
                target.FontSize = size;
            else if (defaultFontSize is { } defSize)
                target.FontSize = defSize;
            else
                target.ClearValue(TextBlock.FontSizeProperty);

            if (GetFontWeight(target) is { } weight)
                target.FontWeight = weight;
            else if (defaultFontWeight is { } defWeight)
                target.FontWeight = defWeight;
            else
                target.ClearValue(TextBlock.FontWeightProperty);

            if (GetFontStyle(target) is { } style)
                target.FontStyle = style;
            else if (defaultFontStyle is { } defStyle)
                target.FontStyle = defStyle;
            else
                target.ClearValue(TextBlock.FontStyleProperty);

            if (GetForeground(target) is { } brush)
                target.Foreground = brush;
            else
                target.ClearValue(TextBlock.ForegroundProperty);
        }

        void OnChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
            if (e.Property == FontFamilyProperty || e.Property == FontSizeProperty ||
                e.Property == FontWeightProperty || e.Property == FontStyleProperty ||
                e.Property == ForegroundProperty)
                Apply();
        }

        target.PropertyChanged += OnChanged;
        Apply();
        return new Subscription(target, OnChanged);
    }

    sealed class Subscription(TextBlock target, EventHandler<AvaloniaPropertyChangedEventArgs> handler) : IDisposable {
        bool _disposed;
        public void Dispose() {
            if (_disposed)
                return;
            _disposed = true;
            target.PropertyChanged -= handler;
        }
    }
}
