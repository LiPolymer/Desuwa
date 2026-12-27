using System.Collections.Immutable;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Media;
using Desuwa.CorePlugin.Elements.AudioVisualizer;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Elements.Typography;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Paint;

public enum BrushKind { None, Solid, Linear, Radial, Image, Acrylic }

public sealed class BrushStopModel : OwnedModel {
    static readonly ModelField<double> OffsetField = new("offset", "色标位置", Properties.Ratio, 0.0,
        drivable: true, showInInspector: false);
    static readonly ModelField<Color> ColorField = new("color", "色标颜色", Properties.Color, default,
        drivable: true, showInInspector: false);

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

    internal static void Register(PluginBuilder builder) {
        builder.Model<BrushStopModel>("brush-stop")
            .Field(OffsetField, static s => s.Offset, static (s, value) => s.Offset = value,
                active: static s => s.Owner is BrushModel { IsGradient: true })
            .Field(ColorField, static s => s.Color, static (s, value) => s.Color = value,
                active: static s => s.Owner is BrushModel { IsGradient: true });
    }
}

public sealed class BrushModel : OwnedModel {
    public override PresentationActivity Activity => Kind == BrushKind.Image &&
        (MediaFiles.MayAnimate(Source) || Drivers.Get("source").Count != 0)
        ? PresentationActivity.Animated : PresentationActivity.Static;

    static readonly PropertyType<BrushKind> KindType = Properties.Enum<BrushKind>(
        (BrushKind.None, "无"),
        (BrushKind.Solid, "纯色"),
        (BrushKind.Linear, "线性渐变"),
        (BrushKind.Radial, "径向渐变"),
        (BrushKind.Image, "图片"),
        (BrushKind.Acrylic, "亚克力"));

    static readonly PropertyType<double> RadiusType = Percent(.001, 10);
    static readonly PropertyType<double> ZoomType = Percent(.05, 20);
    static readonly PropertyType<double> OffsetType = Percent(-10, 10);
    static readonly PropertyType<ResourceReference?> SourceType = Properties.Resource(MediaFiles.Image);

    static PropertyType<double> Percent(double min, double max) =>
        Properties.Number.WithRange(min, max).WithStep(.01, largeStep: .1, dragStep: .01)
            .WithDisplayScale(100).WithUnit("%").WithFormat("0.#");

    readonly Action? _changed;
    ImmutableArray<ColorStop> _stopValues;
    BrushSpec? _value;
    bool _valueValid;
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

    public BrushKind Kind {
        get;
        set {
            bool wasGradient = IsGradient;
            if (SetBrushProperty(ref field, value) && wasGradient != IsGradient)
                OnPropertyChanged(nameof(IsGradient));
        }
    }

    public bool IsGradient => Kind is BrushKind.Linear or BrushKind.Radial;

    public double Opacity {
        get;
        set => SetBrushProperty(ref field, value);
    } = 1;

    public Color Color {
        get;
        set => SetBrushProperty(ref field, value);
    }

    public Vector Start {
        get;
        set => SetBrushProperty(ref field, value);
    } = new(0, .5);

    public Vector End {
        get;
        set => SetBrushProperty(ref field, value);
    } = new(1, .5);

    public Vector Center {
        get;
        set => SetBrushProperty(ref field, value);
    } = new(.5, .5);

    public Vector Origin {
        get;
        set => SetBrushProperty(ref field, value);
    } = new(.5, .5);

    public double RadiusX {
        get;
        set => SetBrushProperty(ref field, value);
    } = .5;

    public double RadiusY {
        get;
        set => SetBrushProperty(ref field, value);
    } = .5;

    public ResourceReference? Source {
        get;
        set => SetBrushProperty(ref field, value);
    }

    public Stretch Stretch {
        get;
        set => SetBrushProperty(ref field, value);
    } = Stretch.UniformToFill;

    public AlignmentX AlignmentX {
        get;
        set => SetBrushProperty(ref field, value);
    } = AlignmentX.Center;

    public AlignmentY AlignmentY {
        get;
        set => SetBrushProperty(ref field, value);
    } = AlignmentY.Center;

    public double Zoom {
        get;
        set => SetBrushProperty(ref field, value);
    } = 1;

    public double OffsetX {
        get;
        set => SetBrushProperty(ref field, value);
    }

    public double OffsetY {
        get;
        set => SetBrushProperty(ref field, value);
    }

    public Color Tint {
        get;
        set => SetBrushProperty(ref field, value);
    }

    public double TintOpacity {
        get;
        set => SetBrushProperty(ref field, value);
    } = 1;

    public double MaterialOpacity {
        get;
        set => SetBrushProperty(ref field, value);
    } = 1;

    public Color Fallback {
        get;
        set => SetBrushProperty(ref field, value);
    }

    bool SetBrushProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null) {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        OnPropertyChanging(propertyName);
        field = value;
        _value = null;
        _valueValid = false;
        OnPropertyChanged(propertyName);
        NotifyValue();
        return true;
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
            if (_valueValid) return _value;
            _value = Kind switch {
                BrushKind.None => null,
                BrushKind.Solid => new SolidSpec(Color) { Opacity = Opacity },
                // A stop list can be temporarily detached during history replay.
                BrushKind.Linear => Stops.Items.Count < 2 ? null
                    : new LinearSpec(StopValues, new(Start.X, Start.Y), new(End.X, End.Y)) { Opacity = Opacity },
                BrushKind.Radial => Stops.Items.Count < 2 ? null
                    : new RadialSpec(StopValues, new(Center.X, Center.Y), new(Origin.X, Origin.Y), RadiusX, RadiusY) { Opacity = Opacity },
                BrushKind.Image => new ImageSpec(Source, Stretch, AlignmentX, AlignmentY, Zoom, OffsetX, OffsetY) { Opacity = Opacity },
                BrushKind.Acrylic => new AcrylicSpec(Tint, TintOpacity, MaterialOpacity, Fallback) { Opacity = Opacity },
                _ => null
            };
            _valueValid = true;
            return _value;
        }
        set {
            if (value == Value) return;
            if (value is GradientSpec gradient && (gradient.Stops.IsDefault || gradient.Stops.Length is < 2 or > 64))
                throw new ArgumentOutOfRangeException(nameof(value), "Expected 2–64 gradient stops.");
            _reconciling = true;
            try {
                if (value == null) {
                    // Dormant stops, including their driver stacks, survive a kind change.
                    Kind = BrushKind.None;
                    return;
                }
                Opacity = value.Opacity;
                switch (value) {
                    case SolidSpec solid:
                        Color = solid.Color;
                        Kind = BrushKind.Solid;
                        break;
                    case LinearSpec linear:
                        if (linear.Stops != _stopValues)
                            ReconcileStops(linear.Stops);
                        Start = new(linear.Start.X, linear.Start.Y);
                        End = new(linear.End.X, linear.End.Y);
                        Kind = BrushKind.Linear;
                        break;
                    case RadialSpec radial:
                        if (radial.Stops != _stopValues)
                            ReconcileStops(radial.Stops);
                        Center = new(radial.Center.X, radial.Center.Y);
                        Origin = new(radial.Origin.X, radial.Origin.Y);
                        RadiusX = radial.RadiusX;
                        RadiusY = radial.RadiusY;
                        Kind = BrushKind.Radial;
                        break;
                    case ImageSpec image:
                        Source = image.Source;
                        Stretch = image.Stretch;
                        AlignmentX = image.AlignmentX;
                        AlignmentY = image.AlignmentY;
                        Zoom = image.Zoom;
                        OffsetX = image.OffsetX;
                        OffsetY = image.OffsetY;
                        Kind = BrushKind.Image;
                        break;
                    case AcrylicSpec acrylic:
                        Tint = acrylic.Tint;
                        TintOpacity = acrylic.TintOpacity;
                        MaterialOpacity = acrylic.MaterialOpacity;
                        Fallback = acrylic.Fallback;
                        Kind = BrushKind.Acrylic;
                        break;
                    default:
                        throw new NotSupportedException($"Unsupported brush type: {value.GetType().Name}");
                }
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
        _value = null;
        _valueValid = false;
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

    static void ValidateStops(BrushModel model, JsonObject _) {
        var stops = model.Stops.Items;
        if (!model.IsGradient && stops.Count == 0)
            return;
        if (stops.Count is < 2 or > 64)
            throw new JsonException("Expected 2–64 gradient stops.");
        double last = 0;
        foreach (var stop in stops) {
            if (stop.Offset is not (>= 0 and <= 1) || stop.Offset < last)
                throw new JsonException("Gradient stops must be ordered between 0 and 1.");
            last = stop.Offset;
        }
    }

    internal static void Register(PluginBuilder builder) {
        BrushStopModel.Register(builder);

        builder.Model<BrushModel>("brush")
            .ValueEditor("画刷", static (model, owner, services, context) => {
                var editor = new BrushEditor {
                    Model = model,
                    Context = context,
                    ParameterServices = services,
                    Value = model.Value,
                    AllowAcrylic = owner is BackgroundModifier || (owner is ShapeElement shape && ReferenceEquals(model, shape.FillModel)),
                    ResolveTarget = owner is Modifier modifier ? host => host.GetLayer(modifier) : owner is Element ? static host => host.View : null,
                    ResolveSlot = owner switch {
                        BorderModifier => static view => (view as BorderRuntime)?.PaintSlot,
                        FadeMaskModifier => static view => (view as FadeMaskRuntime)?.PaintSlot,
                        TypographyModifier => static view => (view as TypographyRuntime)?.PaintSlot,
                        ShapeElement s when ReferenceEquals(model, s.FillModel) => static view => (view as ShapeView)?.FillSlot,
                        ShapeElement s when ReferenceEquals(model, s.StrokeModel) => static view => (view as ShapeView)?.StrokeSlot,
                        TypographyElement t when ReferenceEquals(model, t.FillModel) => static view => (view as TypographyView)?.FillSlot,
                        TypographyElement t when ReferenceEquals(model, t.StrokeModel) => static view => (view as TypographyView)?.StrokeSlot,
                        AudioVisualizerElement a when ReferenceEquals(model, a.FillModel) => static view => (view as AudioVisualizerView)?.FillSlot,
                        AudioVisualizerElement a when ReferenceEquals(model, a.PeakFillModel) => static view => (view as AudioVisualizerView)?.PeakSlot,
                        _ => null
                    }
                };
                void OnChanged(object? _, PropertyChangedEventArgs e) {
                    if (e.PropertyName is nameof(Value) or null or "")
                        editor.SetCurrentValue(BrushEditor.ValueProperty, model.Value);
                }
                void Unsubscribe() => model.PropertyChanged -= OnChanged;
                model.PropertyChanged += OnChanged;
                if (context != null)
                    context.Lifetime.Register(Unsubscribe);
                else
                    editor.DetachedFromVisualTree += (_, _) => Unsubscribe();
                return editor;
            })
            .OwnedCollection("stops", static m => m.Stops)
            .State(ValidateStops, ValidateStops)
            // Discriminator MUST be registered first so conditional fields read against the decoded kind.
            .Field("kind", "画刷类型", KindType, BrushKind.None,
                static m => m.Kind, static (m, v) => m.Kind = v, showInInspector: false)
            .Field("opacity", "不透明度", Properties.Ratio, 1.0,
                static m => m.Opacity, static (m, v) => m.Opacity = v,
                drivable: true, showInInspector: false, when: static m => m.Kind != BrushKind.None)
            .Field("color", "颜色", Properties.Color, default,
                static m => m.Color, static (m, v) => m.Color = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Solid)
            .Field("start", "起点", Properties.RelativePoint, new Vector(0, .5),
                static m => m.Start, static (m, v) => m.Start = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Linear)
            .Field("end", "终点", Properties.RelativePoint, new Vector(1, .5),
                static m => m.End, static (m, v) => m.End = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Linear)
            .Field("center", "中心", Properties.RelativePoint, new Vector(.5, .5),
                static m => m.Center, static (m, v) => m.Center = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Radial)
            .Field("origin", "原点", Properties.RelativePoint, new Vector(.5, .5),
                static m => m.Origin, static (m, v) => m.Origin = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Radial)
            .Field("radiusX", "水平半径", RadiusType, .5,
                static m => m.RadiusX, static (m, v) => m.RadiusX = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Radial)
            .Field("radiusY", "垂直半径", RadiusType, .5,
                static m => m.RadiusY, static (m, v) => m.RadiusY = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Radial)
            .Field("source", "图片", SourceType, null,
                static m => m.Kind == BrushKind.Image ? m.Source : null, static (m, v) => m.Source = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Image)
            .Field("stretch", "拉伸方式", CoreProperties.Stretch, Stretch.UniformToFill,
                static m => m.Stretch, static (m, v) => m.Stretch = v,
                showInInspector: false, when: static m => m.Kind == BrushKind.Image)
            .Field("alignmentX", "水平对齐", CoreProperties.AlignmentX, AlignmentX.Center,
                static m => m.AlignmentX, static (m, v) => m.AlignmentX = v,
                showInInspector: false, when: static m => m.Kind == BrushKind.Image)
            .Field("alignmentY", "垂直对齐", CoreProperties.AlignmentY, AlignmentY.Center,
                static m => m.AlignmentY, static (m, v) => m.AlignmentY = v,
                showInInspector: false, when: static m => m.Kind == BrushKind.Image)
            .Field("zoom", "缩放", ZoomType, 1.0,
                static m => m.Zoom, static (m, v) => m.Zoom = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Image)
            .Field("offsetX", "水平偏移", OffsetType, 0.0,
                static m => m.OffsetX, static (m, v) => m.OffsetX = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Image)
            .Field("offsetY", "垂直偏移", OffsetType, 0.0,
                static m => m.OffsetY, static (m, v) => m.OffsetY = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Image)
            .Field("tint", "着色", Properties.Color, default,
                static m => m.Tint, static (m, v) => m.Tint = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Acrylic)
            .Field("tintOpacity", "着色不透明度", Properties.Ratio, 1.0,
                static m => m.TintOpacity, static (m, v) => m.TintOpacity = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Acrylic)
            .Field("materialOpacity", "材质不透明度", Properties.Ratio, 1.0,
                static m => m.MaterialOpacity, static (m, v) => m.MaterialOpacity = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Acrylic)
            .Field("fallback", "回退颜色", Properties.Color, default,
                static m => m.Fallback, static (m, v) => m.Fallback = v,
                drivable: true, showInInspector: false, when: static m => m.Kind == BrushKind.Acrylic);
    }
}
