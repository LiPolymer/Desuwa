using Avalonia.Controls;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Properties;

namespace Desuwa.Framework.Runtime;

// A property-backed decorator only paints the sampled values. It never owns the clock.
public abstract class PropertyLayer<T> : Decorator, IModifierRuntime<T> where T : PropertyModifier {
    T _model = null!;
    ElementContext _element = null!;
    bool _bound;

    public Decorator Mount(T model, ModifierContext context) {
        _model = model;
        _element = context.Element;
        _element.PausedChanged += OnPause;
        return this;
    }

    public void Update(T model) {
        Listen(model.Properties.HasBindings && !_element.IsPaused);
        Apply(model, _element.Day.SampleFrame);
    }

    void Listen(bool bound) {
        if (_bound == bound)
            return;
        _bound = bound;
        if (bound)
            _element.Day.Changed += RefreshSample;
        else
            _element.Day.Changed -= RefreshSample;
    }

    void OnPause(bool paused) {
        Listen(!paused && _model.Properties.HasBindings);
        if (_bound)
            RefreshSample();
    }

    protected abstract void Apply(T model, PropertyFrame frame);

    protected void RefreshSample() {
        Apply(_model, _element.Day.SampleFrame);
        _element.InvalidatePresentation();
    }

    public void Unmount() {
        _element.PausedChanged -= OnPause;
        Listen(false);
    }
}
