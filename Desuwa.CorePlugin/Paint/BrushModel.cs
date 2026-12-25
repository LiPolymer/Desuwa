using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Paint;

public sealed class BrushStopModel : OwnedModel {
    public BrushStopModel() : base(identified: true) { }

    public double Offset {
        get;
        set {
            if (SetProperty(ref field, value))
                (Owner as BrushModel)?.StopsChanged();
        }
    }

    public Color Color {
        get;
        set {
            if (SetProperty(ref field, value))
                (Owner as BrushModel)?.StopsChanged();
        }
    }
}

public sealed class BrushModel : OwnedModel {
    readonly Action? _changed;
    ImmutableArray<ColorStop> _stopValues;
    GradientSpec? _gradient;
    bool _reconciling;
    bool _pendingChange;

    public BrushModel() {
        Stops = new(this);
        Stops.PropertyChanged += (_, _) => StopsChanged();
    }

    public BrushModel(ModelNode owner, Action changed, BrushSpec? initial = null) : this() {
        Value = initial;
        AttachTo(owner);
        _changed = changed;
    }

    public OwnedList<BrushStopModel> Stops { get; }

    // History replays geometry and the list independently. In particular a base
    // change must never reconstruct children from an earlier immutable snapshot.
    public BrushSpec? BaseValue {
        get;
        set {
            if (value is GradientSpec gradient && !gradient.Stops.IsDefaultOrEmpty)
                value = gradient with { Stops = [] };
            if (field == value) return;
            OnPropertyChanging();
            field = value;
            _gradient = null;
            OnPropertyChanged();
            NotifyValue();
        }
    }

    internal ImmutableArray<ColorStop> StopValues {
        get {
            if (!_stopValues.IsDefault) return _stopValues;
            var stops = ImmutableArray.CreateBuilder<ColorStop>(Stops.Items.Count);
            foreach (var stop in Stops.Items)
                stops.Add(new(stop.Offset, stop.Color, stop.Id!.Value));
            return _stopValues = stops.MoveToImmutable();
        }
    }

    public BrushSpec? Value {
        get {
            if (BaseValue is not GradientSpec gradient) return BaseValue;
            // A list can be temporarily detached during history replay.
            if (Stops.Items.Count < 2) return null;
            return _gradient ??= gradient with { Stops = StopValues };
        }
        set {
            if (value == Value) return;
            if (value is not GradientSpec gradient) {
                // Dormant stops, including their stacks, survive a kind change.
                BaseValue = value;
                return;
            }
            if (gradient.Stops.IsDefault || gradient.Stops.Length is < 2 or > 64)
                throw new ArgumentOutOfRangeException(nameof(value), "Expected 2–64 gradient stops.");
            _reconciling = true;
            try {
                if (gradient.Stops != _stopValues)
                    ReconcileStops(gradient.Stops);
                BaseValue = gradient;
            } finally {
                _reconciling = false;
                if (_pendingChange) {
                    _pendingChange = false;
                    NotifyValue();
                }
            }
        }
    }

    void ReconcileStops(ImmutableArray<ColorStop> values) {
        var current = Stops.Items;
        int index = 0;
        while (index < current.Count && index < values.Length && current[index].Id == values[index].Key) {
            Update(current[index], values[index]);
            index++;
        }
        if (index == current.Count && index == values.Length) return;

        // Only allocate a new order on structural edits. Keys from another brush
        // (e.g. a shared template) must not become duplicate document IDs.
        var remaining = index < current.Count && index < values.Length
            ? new Dictionary<Guid, BrushStopModel>(current.Count - index) : null;
        var next = ImmutableList.CreateBuilder<BrushStopModel>();
        for (int i = 0; i < current.Count; i++) {
            var item = current[i];
            if (i < index) next.Add(item);
            else remaining?.Add(item.Id!.Value, item);
        }
        for (; index < values.Length; index++) {
            var value = values[index];
            if (remaining == null || !remaining.Remove(value.Key, out var stop))
                stop = new BrushStopModel();
            Update(stop, value);
            next.Add(stop);
        }
        Stops.Items = next.ToImmutable();

        static void Update(BrushStopModel stop, ColorStop value) {
            stop.Offset = value.Offset;
            stop.Color = value.Color;
        }
    }

    internal void StopsChanged() {
        _stopValues = default;
        _gradient = null;
        NotifyValue();
    }

    void NotifyValue() {
        if (_reconciling) {
            _pendingChange = true;
            return;
        }
        OnPropertyChanged(nameof(Value));
        _changed?.Invoke();
    }

    internal static void Register(PluginBuilder builder) {
        builder.Model<BrushStopModel>("brush-stop")
            .Field(Number("offset", "色标位置", 0, 0, 1, transient: false), static s => s.Offset,
                static (s, value) => s.Offset = value, active: static s => s.Owner is BrushModel { BaseValue: GradientSpec })
            .Field(ColorField("color", "色标颜色", transient: false), static s => s.Color,
                static (s, value) => s.Color = value, active: static s => s.Owner is BrushModel { BaseValue: GradientSpec });

        var brush = builder.Model<BrushModel>("brush")
            .ValueEditor("画刷", static (model, owner, services, context) => {
                var editor = new BrushEditor {
                    Model = model, Context = context, ParameterServices = services, Value = model.Value,
                    AllowAcrylic = owner is Modifiers.Appearance.BackgroundModifier
                };
                model.PropertyChanged += (_, e) => {
                    if (e.PropertyName == nameof(Value))
                        editor.SetCurrentValue(BrushEditor.ValueProperty, model.Value);
                };
                return editor;
            })
            .OwnedCollection("stops", static m => m.Stops)
            .FileSlot(MediaFiles.ImageSlot, static m => (m.BaseValue as ImageSpec)?.Source, static (m, source) => {
                if (m.BaseValue is ImageSpec image && image.Source != source)
                    m.BaseValue = image with { Source = source };
            })
            .State(BrushState.Write, BrushState.Read);

        Bind(Number("opacity", "不透明度", 1, 0, 1), static (BrushSpec b) => b.Opacity, static (b, n) => b with { Opacity = n });
        Bind(ColorField("color", "颜色"), static (SolidSpec b) => b.Color, static (b, c) => b with { Color = c });
        Bind(Position("start", "起点", new(0, .5)), static (LinearSpec b) => new Vector(b.Start.X, b.Start.Y), static (b, v) => b with { Start = new(v.X, v.Y) });
        Bind(Position("end", "终点", new(1, .5)), static (LinearSpec b) => new Vector(b.End.X, b.End.Y), static (b, v) => b with { End = new(v.X, v.Y) });
        Bind(Position("center", "中心", new(.5, .5)), static (RadialSpec b) => new Vector(b.Center.X, b.Center.Y), static (b, v) => b with { Center = new(v.X, v.Y) });
        Bind(Position("origin", "原点", new(.5, .5)), static (RadialSpec b) => new Vector(b.Origin.X, b.Origin.Y), static (b, v) => b with { Origin = new(v.X, v.Y) });
        Bind(Number("radiusX", "水平半径", .5, .001, 10), static (RadialSpec b) => b.RadiusX, static (b, n) => b with { RadiusX = n });
        Bind(Number("radiusY", "垂直半径", .5, .001, 10), static (RadialSpec b) => b.RadiusY, static (b, n) => b with { RadiusY = n });
        Bind(Number("zoom", "缩放", 1, .05, 20), static (ImageSpec b) => b.Zoom, static (b, n) => b with { Zoom = n });
        Bind(Number("offsetX", "水平偏移", 0, -10, 10), static (ImageSpec b) => b.OffsetX, static (b, n) => b with { OffsetX = n });
        Bind(Number("offsetY", "垂直偏移", 0, -10, 10), static (ImageSpec b) => b.OffsetY, static (b, n) => b with { OffsetY = n });
        Bind(ColorField("tint", "着色"), static (AcrylicSpec b) => b.Tint, static (b, c) => b with { Tint = c });
        Bind(Number("tintOpacity", "着色不透明度", 1, 0, 1), static (AcrylicSpec b) => b.TintOpacity, static (b, n) => b with { TintOpacity = n });
        Bind(Number("materialOpacity", "材质不透明度", 1, 0, 1), static (AcrylicSpec b) => b.MaterialOpacity, static (b, n) => b with { MaterialOpacity = n });
        Bind(ColorField("fallback", "回退颜色"), static (AcrylicSpec b) => b.Fallback, static (b, c) => b with { Fallback = c });

        // A discriminated brush only persists the active kind's fields via its
        // codec. The slots themselves remain registered across kind changes.
        void Bind<TSpec, T>(ModelField<T> field, Func<TSpec, T> get, Func<TSpec, T, BrushSpec> set) where TSpec : BrushSpec =>
            brush.Field(field, m => m.BaseValue is TSpec spec ? get(spec) : field.DefaultValue, (m, value) => {
                if (m.BaseValue is TSpec spec) m.BaseValue = set(spec, value);
            }, active: static m => m.BaseValue is TSpec);

        static ModelField<double> Number(string id, string label, double initial, double min, double max, bool transient = true) =>
            new(id, label, initial, min, max, Step: .01, DisplayScale: 100, Drivable: true, Transient: transient,
                ShowInInspector: false, Slot: DriverSlot.Number(id, label, min, max, "%", displayScale: 100));
        static ModelField<Vector> Position(string id, string label, Vector initial) =>
            new(id, label, initial, -10, 10, Step: .01, DisplayScale: 100, Drivable: true, Transient: true,
                ShowInInspector: false, Slot: DriverSlot.Vector2(id, label, -10, 10, "%", displayScale: 100));
        static ModelField<Color> ColorField(string id, string label, bool transient = true) =>
            new(id, label, default, Drivable: true, Transient: transient, ShowInInspector: false, Slot: DriverSlot.Color(id, label));
    }
}
