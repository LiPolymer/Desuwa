using Avalonia.Controls;
using Desuwa.Framework.Expressions;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Properties;

namespace Desuwa.Framework.Runtime;

// A property-backed decorator only paints the sampled values. It never owns the clock.
public abstract class PropertyLayer<T> : Decorator, IModifierRuntime<T> where T : PropertyModifier {
    T _model = null!;
    ElementContext _element = null!;
    bool _listeningDay;
    readonly Dictionary<ExpressionNode, IDisposable> _observed = [];

    public Decorator Mount(T model, ModifierContext context) {
        _model = model;
        _element = context.Element;
        _element.PausedChanged += OnPause;
        return this;
    }

    public void Update(T model) {
        Listen(!_element.IsPaused);
        Apply(model, _element.Expressions.Frame);
    }

    void Listen(bool live) {
        bool day = live && _model.Properties.HasDayTracks;
        if (_listeningDay != day) {
            _listeningDay = day;
            if (day)
                _element.Day.Changed += RefreshSample;
            else
                _element.Day.Changed -= RefreshSample;
        }

        var bindings = live ? _model.Properties.Bindings.ToHashSet() : [];
        foreach (var old in _observed.Keys.Where(x => !bindings.Contains(x)).ToArray()) {
            _observed[old].Dispose();
            _observed.Remove(old);
        }
        foreach (var expression in bindings) {
            if (!_observed.ContainsKey(expression))
                _observed.Add(expression, _element.Expressions.Observe(expression, RefreshSample));
        }
    }

    void OnPause(bool paused) {
        Listen(!paused);
        if (!paused && _model.Properties.HasBindings)
            RefreshSample();
    }

    protected abstract void Apply(T model, PropertyFrame frame);

    protected void RefreshSample() {
        Apply(_model, _element.Expressions.Frame);
        _element.InvalidatePresentation();
    }

    public void Unmount() {
        _element.PausedChanged -= OnPause;
        Listen(false);
    }
}
