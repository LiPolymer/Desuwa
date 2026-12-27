using System.Collections.Immutable;
using System.ComponentModel;
using Avalonia;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Scene;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Paint;

/// <summary>One visual's effective paint. The model and its stop order remain undriven.</summary>
internal sealed class BrushBinding : IDisposable {
    readonly BrushModel _model;
    readonly ElementContext _context;
    readonly Visual? _hoverLayer;
    readonly Action _changed;
    BrushSpec? _basis;
    Subscription? _brush;
    ImmutableList<BrushStopModel> _items = [];
    Dictionary<BrushStopModel, Subscription>? _bindings;
    ImmutableArray<ColorStop> _stops;
    bool _syncing;
    bool _disposed;

    public BrushSpec? Value { get; private set; }

    public BrushBinding(BrushModel model, ElementContext context, Action changed, Visual? hoverLayer = null) {
        _model = model;
        _context = context;
        _changed = changed;
        _hoverLayer = hoverLayer;
        model.PropertyChanged += OnModelChanged;
        model.Drivers.Changed += OnBrushDriversChanged;
        try {
            Sync(notify: false);
        } catch {
            Dispose();
            throw;
        }
    }

    // Empty stacks only need a change listener. A live engine binding handles edits
    // to existing stacks, including their internal parameters and active slots.
    void OnBrushDriversChanged() {
        if ((_model.Drivers.Count != 0) != (_brush != null))
            Sync();
    }

    void OnStopDriversChanged() {
        foreach (var stop in _items) {
            if ((stop.Drivers.Count != 0) != (_bindings?.ContainsKey(stop) == true)) {
                Sync();
                return;
            }
        }
    }

    void OnModelChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(BrushModel.Value) or null or "")
            Sync();
    }

    void Sync(bool notify = true) {
        if (_disposed) return;
        _syncing = true;
        try {
            _basis = _model.Value;
            if (_model.Drivers.Count != 0)
                _brush ??= new Subscription(this, _model);
            else {
                _brush?.Dispose();
                _brush = null;
            }

            ImmutableList<BrushStopModel> next = _basis is GradientSpec ? _model.Stops.Items : [];
            if (next != _items) {
                foreach (var stop in _items) {
                    if (next.Contains(stop)) continue;
                    stop.Drivers.Changed -= OnStopDriversChanged;
                    Unbind(stop);
                }
                foreach (var stop in next)
                    if (!_items.Contains(stop)) stop.Drivers.Changed += OnStopDriversChanged;
                _items = next;
            }
            foreach (var stop in _items) {
                if (stop.Drivers.Count == 0)
                    Unbind(stop);
                else if (!(_bindings ??= []).ContainsKey(stop))
                    _bindings.Add(stop, new Subscription(this, stop));
            }
        } finally {
            _syncing = false;
        }
        Apply(stopsChanged: true, notify);
    }

    void Unbind(BrushStopModel stop) {
        if (_bindings != null && _bindings.Remove(stop, out var binding)) binding.Dispose();
    }

    sealed class Subscription : IDisposable {
        readonly BrushBinding _owner;
        readonly IDisposable _handle;
        public IDriverValues? Values { get; private set; }

        public Subscription(BrushBinding owner, OwnedModel model) {
            _owner = owner;
            Values = owner._context.BindDrivers(model, Update, out _handle, owner._hoverLayer);
        }

        void Update(IDriverValues values) {
            Values = values;
            _owner.Apply(stopsChanged: this != _owner._brush);
        }

        public void Dispose() => _handle.Dispose();
    }

    void Apply(bool stopsChanged, bool notify = true) {
        // Binding a new node can synchronously sample it before its siblings are ready.
        if (_syncing || _disposed) return;
        if (stopsChanged)
            _stops = _basis is GradientSpec gradient ? ResolveStops(gradient.Stops) : default;
        var next = _brush?.Values is { HasDrivers: true } values && _basis != null
            ? ResolveBrush(_basis, values)
            : _basis is GradientSpec g && g.Stops != _stops ? g with { Stops = _stops } : _basis;
        if (Value == next) return;
        Value = next;
        if (_context.Purpose == ScenePurpose.Thumbnail && next is ImageSpec { Source: { } source })
            _context.Services.Require<PreviewMedia>().IncludeBrush(source);
        if (notify) _changed();
    }

    ImmutableArray<ColorStop> ResolveStops(ImmutableArray<ColorStop> basis) {
        if (_bindings is not { Count: > 0 }) {
            int i = 1;
            while (i < basis.Length && basis[i - 1].Offset <= basis[i].Offset) i++;
            if (i == basis.Length) return basis;
        }

        // Gradients have at most 64 stops. Stable insertion preserves document order
        // for ties, including when several driven offsets clamp to the same edge.
        Span<ColorStop> sorted = stackalloc ColorStop[basis.Length];
        for (int i = 0; i < basis.Length; i++) {
            var stop = basis[i];
            if (_bindings?.GetValueOrDefault(_items[i])?.Values is { HasDrivers: true } values)
                stop = stop with {
                    Offset = Math.Clamp(values.GetNumber("offset", stop.Offset), 0, 1),
                    Color = values.GetColor("color", stop.Color)
                };
            int j = i;
            while (j > 0 && sorted[j - 1].Offset > stop.Offset) {
                sorted[j] = sorted[j - 1];
                j--;
            }
            sorted[j] = stop;
        }
        if (sorted.SequenceEqual(basis.AsSpan())) return basis;
        if (sorted.SequenceEqual(_stops.AsSpan())) return _stops;
        return ImmutableArray.Create<ColorStop>(sorted);
    }

    BrushSpec ResolveBrush(BrushSpec basis, IDriverValues values) {
        // The engine clamps numeric/vector values to the registered slot bounds.
        Point Position(string id, Point point) {
            var vector = values.GetVector(id, new Vector(point.X, point.Y));
            return new Point(vector.X, vector.Y);
        }
        double opacity = values.GetNumber("opacity", basis.Opacity);
        return basis switch {
            SolidSpec s => s with { Opacity = opacity, Color = values.GetColor("color", s.Color) },
            LinearSpec l => l with {
                Opacity = opacity, Stops = _stops,
                Start = Position("start", l.Start), End = Position("end", l.End)
            },
            RadialSpec r => r with {
                Opacity = opacity, Stops = _stops,
                Center = Position("center", r.Center), Origin = Position("origin", r.Origin),
                RadiusX = values.GetNumber("radiusX", r.RadiusX), RadiusY = values.GetNumber("radiusY", r.RadiusY)
            },
            ImageSpec i => i with {
                Source = values.GetResource("source", DriverValue.FromResource(MediaFiles.Image, i.Source)).AsResource(),
                Opacity = opacity, Zoom = values.GetNumber("zoom", i.Zoom),
                OffsetX = values.GetNumber("offsetX", i.OffsetX), OffsetY = values.GetNumber("offsetY", i.OffsetY)
            },
            AcrylicSpec a => a with {
                Opacity = opacity, Tint = values.GetColor("tint", a.Tint),
                TintOpacity = values.GetNumber("tintOpacity", a.TintOpacity),
                MaterialOpacity = values.GetNumber("materialOpacity", a.MaterialOpacity),
                Fallback = values.GetColor("fallback", a.Fallback)
            },
            _ => throw new NotSupportedException($"Unsupported brush type: {basis.GetType().Name}")
        };
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        _model.PropertyChanged -= OnModelChanged;
        _model.Drivers.Changed -= OnBrushDriversChanged;
        _brush?.Dispose();
        foreach (var stop in _items) {
            stop.Drivers.Changed -= OnStopDriversChanged;
            Unbind(stop);
        }
    }
}
