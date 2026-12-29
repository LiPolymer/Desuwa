using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;

namespace DesuwaPlugin.Elements;

public sealed partial class SampleElementView : UserControl, IElementView<SampleElement> {
    SampleElement? _model;
    IDriverValues? _drivers;

    public SampleElementView() {
        InitializeComponent();
    }

    public void Mount(SampleElement model, ElementContext context) {
        _model = model;
        _drivers = context.BindDrivers(_ => Apply());
        Apply();
    }

    public void Update(SampleElement model) {
        _model = model;
        Apply();
    }

    public void Unmount() {
        _drivers = null;
        _model = null;
    }

    void Apply() {
        if (_model == null)
            return;
        MessageText.Text = _model.Message;
        MessageText.Foreground = new SolidColorBrush(_drivers?.Get(SampleElement.AccentField) ?? _model.Accent);
        Opacity = _drivers?.Get(SampleElement.BannerOpacityField) ?? _model.BannerOpacity;
    }
}
