using System.ComponentModel;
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
    bool _refreshing;

    public HoverOpacityInspector() {
        InitializeComponent();
        RestOpacityNumber.ValueChanged += (_, e) => {
            if (!_refreshing && _model is { } model)
                model.RestOpacity = e.NewValue / 100;
        };
        HoverOpacityNumber.ValueChanged += (_, e) => {
            if (!_refreshing && _model is { } model)
                model.HoverOpacity = e.NewValue / 100;
        };
    }

    public void Mount(HoverOpacityModifier target, InspectorContext context) {
        _model = target;
        target.PropertyChanged += OnModelChanged;
        RefreshValues(target);
        _context = context;
        context.PreviewChanged += RefreshHost;
        RefreshHost();
    }

    void OnModelChanged(object? sender, PropertyChangedEventArgs e) => RefreshValues((HoverOpacityModifier)sender!);

    void RefreshValues(HoverOpacityModifier target) {
        _refreshing = true;
        try {
            RestOpacityNumber.Value = target.RestOpacity * 100;
            HoverOpacityNumber.Value = target.HoverOpacity * 100;
        } finally {
            _refreshing = false;
        }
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
        if (_model is not null)
            _model.PropertyChanged -= OnModelChanged;
        if (_context is not null)
            _context.PreviewChanged -= RefreshHost;
        _context = null;
        RefreshHost();
        _model = null;
    }
}
