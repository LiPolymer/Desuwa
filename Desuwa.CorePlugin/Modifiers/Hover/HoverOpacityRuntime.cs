using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Modifiers.Hover;

public sealed class HoverOpacityRuntime : Border, IModifierRuntime<HoverOpacityModifier> {
    // Animate the mix, not the endpoints: editing either setting also updates an in-flight fade.
    public static readonly StyledProperty<double> ProgressProperty =
        AvaloniaProperty.Register<HoverOpacityRuntime, double>(nameof(Progress));

    public double Progress {
        get => GetValue(ProgressProperty);
        private set => SetValue(ProgressProperty, value);
    }

    HoverOpacityModifier? _model;
    ModifierContext? _context;
    IDriverValues? _drivers;
    int _durationMs;

    public Decorator Mount(HoverOpacityModifier model, ModifierContext context) {
        _model = model;
        _context = context;
        Background = Brushes.Transparent;
        context.PreviewPointerChanged += UpdatePointer;
        _drivers = context.BindDrivers(_ => {
            if (_model is not null)
                UpdateOpacity(_model);
        });
        return this;
    }

    public void Update(HoverOpacityModifier model) {
        _model = model;
        if (_durationMs != model.DurationMs) {
            _durationMs = model.DurationMs;
            // A running Avalonia transition captures its duration when it starts.
            var progress = Progress;
            Transitions = null;
            if (_durationMs > 0) {
                Progress = progress;
                Transitions = [new DoubleTransition {
                    Property = ProgressProperty, Duration = TimeSpan.FromMilliseconds(_durationMs)
                }];
            }
        }
        UpdatePointer();
        UpdateOpacity(model);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == IsPointerOverProperty)
            UpdatePointer();
        else if (change.Property == ProgressProperty && _model is not null)
            UpdateOpacity(_model);
    }

    void UpdatePointer() {
        if (_context is not null)
            Progress = IsPointerOver || _context.IsPreviewPointerOver ? 1 : 0;
    }

    void UpdateOpacity(HoverOpacityModifier model) {
        var rest = _drivers?.Get(HoverOpacityModifier.RestOpacityField, model.RestOpacity) ?? model.RestOpacity;
        var hover = _drivers?.Get(HoverOpacityModifier.HoverOpacityField, model.HoverOpacity) ?? model.HoverOpacity;
        Opacity = double.Lerp(rest, hover, Progress);
        _context?.Element.InvalidatePresentation();
    }

    public void Unmount() {
        if (_context is not null)
            _context.PreviewPointerChanged -= UpdatePointer;
        _drivers = null;
        _context = null;
        _model = null;
        Transitions = null;
    }
}
