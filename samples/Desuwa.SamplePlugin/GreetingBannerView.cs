using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;

namespace Desuwa.SamplePlugin;

public sealed class GreetingBannerView : Border, IElementView<GreetingBannerElement> {
    readonly TextBlock _text = new() { FontSize = 20 };
    GreetingBannerElement? _model;
    IDriverValues? _drivers;

    public GreetingBannerView() => Child = _text;

    public void Mount(GreetingBannerElement model, ElementContext context) {
        _model = model;
        _drivers = context.BindDrivers(_ => Apply());
        Apply();
    }

    public void Update(GreetingBannerElement model) {
        _model = model;
        Apply();
    }

    void Apply() {
        if (_model == null) return;
        _text.Text = _model.Message;
        _text.FontWeight = _model.Tone == GreetingTone.Bold ? FontWeight.Bold : FontWeight.Normal;
        _text.Foreground = new SolidColorBrush(_drivers?.Get(GreetingBannerElement.AccentField) ?? _model.Accent);
        Opacity = _drivers?.Get(GreetingBannerElement.BannerOpacityField) ?? _model.BannerOpacity;
    }

    public void Unmount() {
        _drivers = null;
        _model = null;
    }
}
