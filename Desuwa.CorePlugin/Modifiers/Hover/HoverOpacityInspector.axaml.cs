using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Modifiers.Hover;

public partial class HoverOpacityInspector : UserControl, IInspector<HoverOpacityModifier> {
    InspectorContext? _context;
    HoverOpacityModifier? _model;
    ElementHost? _host;
    HoverOpacityRuntime? _runtime;

    public HoverOpacityInspector() => InitializeComponent();

    public void Mount(HoverOpacityModifier target, InspectorContext context) {
        _model = target;
        OpacityFields.Child = context.EditFields(target, HoverOpacityModifier.RestOpacityField, HoverOpacityModifier.HoverOpacityField);
        _context = context;
        context.PreviewChanged += RefreshHost;
        RefreshHost();
    }

    void RefreshHost() {
        var host = _context?.SelectedHosts.FirstOrDefault();
        if (_host == host)
            return;
        if (_host is not null)
            _host.RuntimesChanged -= RefreshRuntime;
        _host = host;
        if (_host is not null)
            _host.RuntimesChanged += RefreshRuntime;
        RefreshRuntime();
    }

    void RefreshRuntime() {
        var runtime = _host?.GetRuntime(_model!) as HoverOpacityRuntime;
        if (_runtime == runtime)
            return;
        if (_runtime is not null)
            _runtime.PropertyChanged -= OnLayerChanged;
        _runtime = runtime;
        if (_runtime is not null)
            _runtime.PropertyChanged += OnLayerChanged;
        CurrentText.Text = _runtime?.Opacity.ToString("P0") ?? "—";
    }

    void OnLayerChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        if (e.Property == OpacityProperty)
            CurrentText.Text = _runtime!.Opacity.ToString("P0");
    }

    public void Unmount() {
        OpacityFields.Child = null;
        if (_context is not null)
            _context.PreviewChanged -= RefreshHost;
        _context = null;
        RefreshHost();
        _model = null;
    }
}
