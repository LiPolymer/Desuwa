using System.ComponentModel;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Sources.Media;

// Unstacked base edits don't run a driver plan. Observe those too, without writing resolved values to the model.
internal sealed class MediaSourceBinding : IDisposable {
    readonly ElementContext _context;
    readonly ModelField<ResourceReference?> _field;
    readonly Func<ResourceReference?> _read;
    readonly Action<ResourceReference?> _switch;
    readonly IDriverValues _drivers;
    ResourceReference? _current;
    bool _initialized;
    bool _disposed;

    internal MediaSourceBinding(ElementContext context, ModelField<ResourceReference?> field,
        Func<ResourceReference?> read, Action<ResourceReference?> switchSource) {
        _context = context;
        _field = field;
        _read = read;
        _switch = switchSource;
        _drivers = context.BindDrivers(Apply);
        if (!_initialized) Apply(_drivers);
        context.Element.PropertyChanged += OnChanged;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(Elements.Image.ImageElement.Source)) Apply(_drivers);
    }

    void Apply(IDriverValues values) {
        if (_disposed) return;
        var next = values.Get(_field, _read());
        if (_initialized && next == _current) return;
        _initialized = true;
        _current = next;
        _switch(next);
    }

    public void Dispose() {
        _disposed = true;
        _context.Element.PropertyChanged -= OnChanged;
        _current = null;
    }
}
