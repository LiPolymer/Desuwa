using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;

namespace Desuwa.Framework.Plugins;

/// <summary>Stable field metadata backed by a <see cref="PropertyType"/>. The registered copy also carries model accessors.</summary>
public abstract record ModelField {
    private protected ModelField(string id, string label, PropertyType type) {
        Id = id;
        Label = label;
        Type = type;
    }

    public string Id { get; internal init; }
    public string Label { get; }
    public PropertyType Type { get; internal init; }
    public bool Drivable { get; init; }
    public bool Transient { get; init; }
    public bool ShowInInspector { get; init; } = true;
    public bool Exposable { get; init; } = true;
    public Func<IDrivable, bool>? Visible { get; internal init; }
    public Func<IDrivable, bool>? Active { get; internal init; }
    public Func<IDrivable, bool>? Persist { get; internal init; }
    public Func<IDrivable, bool>? UseSlotUnits { get; internal init; }
    public DriverSlot? Slot { get; internal init; }

    public PropertyHints Hints => Type.Hints;
    public DriverValueKind? SignalKind => Type.SignalKind;
    public double Min => Type.Hints.Number?.Min ?? -DriverMath.MaxAmount;
    public double Max => Type.Hints.Number?.Max ?? DriverMath.MaxAmount;
    public double Step => Type.Hints.Number?.Step ?? 0.1;
    public double DisplayScale => Type.Hints.Number?.DisplayScale ?? 1;
    public ImmutableArray<FieldChoice> Choices => Type.Hints.Choice?.Choices ?? [];

    public bool IsBound => HasGetter;
    public bool IsWritable => HasSetter;
    internal abstract bool HasGetter { get; }
    internal abstract bool HasSetter { get; }

    public abstract object? DefaultObject { get; }
    public abstract object? ReadObject(IDrivable model);
    public abstract void WriteObject(IDrivable model, object? value);
    public abstract bool AcceptsObject(object? value);
    public abstract JsonNode? EncodeValue(IDrivable model);
    public abstract void DecodeValue(IDrivable model, JsonNode? node);

    public bool ShouldPersist(IDrivable model) => !Transient && (Persist == null || Persist(model));

    // Signal bridge (valid only when Type.SupportsSignal is true)
    public abstract DriverValue DefaultSignal { get; }
    public abstract DriverValue ReadSignal(IDrivable model);
    public abstract void WriteSignal(IDrivable model, DriverValue value);
    public abstract bool AcceptsSignal(DriverValue value);

    // Reference bridge (active when Type.HasReferences is true)
    public abstract void CollectReferences(IDrivable model, Action<ContentReference> visit);
    public abstract void RemapIds(IDrivable model, Func<Guid, Guid?> remap);
    public abstract void RemapFiles(IDrivable model, Func<FileReference?, FileReference?> remap);

    // Zero-reflection typed binding factories
    public abstract IPropertyBinding CreateModelBinding(IDrivable model, IPropertyEditSession? editSession = null);
    public abstract IPropertyBinding CreateMultiBinding(IReadOnlyList<IDrivable> targets, IPropertyEditSession? editSession = null);
    public abstract IPropertyBinding CreatePreviewBinding(object? initial, Action<object?>? onChanged = null, bool isReadOnly = false);
    public abstract IPropertyBinding CreateOverrideBinding(
        object? defaultValue,
        Func<(bool HasOverride, object? Value)> read,
        Action<object?> write,
        Action clear,
        Action<Action>? subscribe = null,
        Action<Action>? unsubscribe = null,
        IPropertyEditSession? editSession = null,
        bool isReadOnly = false);

    internal static void ValidateKey(string key) {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key.Contains('/') || key.StartsWith('$'))
            throw new ArgumentException($"Invalid field key '{key}'.");
    }

    /// <summary>Creates a pre-bound <see cref="ModelField{TValue}"/> with typed getter/setter accessors (used by source generators and reusable declarations).</summary>
    public static ModelField<TValue> Bind<TModel, TValue>(
        string id,
        string label,
        PropertyType<TValue> type,
        TValue defaultValue,
        Func<TModel, TValue> getter,
        Action<TModel, TValue> setter,
        bool drivable = false,
        bool transient = false,
        bool showInInspector = true,
        bool exposable = true,
        Func<TModel, bool>? visible = null,
        Func<TModel, bool>? active = null,
        Func<TModel, bool>? persist = null,
        Func<TModel, bool>? when = null,
        DriverSlot? slot = null) where TModel : class, IDrivable {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(getter);
        ArgumentNullException.ThrowIfNull(setter);
        if (when != null) {
            if (visible != null || active != null || persist != null)
                throw new ArgumentException($"Cannot combine 'when' with explicit predicates on field '{id}'.");
            visible = active = persist = when;
        }
        return new ModelField<TValue>(id, label, type, defaultValue,
            drivable: drivable, transient: transient, showInInspector: showInInspector, exposable: exposable,
            visible: visible == null ? null : model => visible((TModel)model),
            active: active == null ? null : model => active((TModel)model),
            persist: persist == null ? null : model => persist((TModel)model),
            slot: slot) {
            TypedGetter = model => getter((TModel)model),
            TypedSetter = (model, value) => setter((TModel)model, value)
        };
    }

    internal virtual DriverSlot CreateBoundDriverSlot() {
        var signal = Type.SignalKind.HasValue ? Type : throw new InvalidOperationException($"Field '{Id}' cannot create a driver slot without a signal adapter.");
        var slot = Slot ?? signal.CreateDriverSlot(Id, Label)!;
        return slot with {
            ReadBase = ReadSignal,
            Active = Active
        };
    }

    internal virtual void Validate() {
        ValidateKey(Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(Label);
        Type.Validate();
        if (!AcceptsObject(DefaultObject))
            throw new ArgumentException($"Default value for field '{Id}' is invalid.");
        if (Drivable && !Type.SupportsSignal)
            throw new ArgumentException($"Field '{Id}' cannot be drivable because '{Type.ValueType.Name}' has no signal adapter.");
        if (!Drivable && Slot != null)
            throw new ArgumentException($"Non-drivable field '{Id}' cannot declare a DriverSlot.");
        if (Slot != null && (Slot.Id != Id || Slot.Kind != Type.SignalKind || Slot.Active != null || Slot.ReadBase != null))
            throw new ArgumentException($"Invalid driver slot on field '{Id}'.");
    }

    internal static ModelField FromDriverSlot(DriverSlot slot) {
        var step = slot.DisplayScale > 0 ? slot.SmallChange / slot.DisplayScale : slot.SmallChange;
        if (!double.IsFinite(step) || step <= 0) step = 0.1;
        return slot.Kind switch {
            DriverValueKind.Number => new ModelField<double>(slot.Id, slot.Label,
                Properties.Number.WithRange(slot.Min, slot.Max, slot.Clamp).WithStep(step).WithDisplayScale(slot.DisplayScale).WithUnit(slot.Unit).WithFormat(slot.Format),
                0, drivable: true, transient: true, showInInspector: false, active: slot.Active) {
                TypedGetter = model => slot.ReadBase!(model).AsNumber()
            },
            DriverValueKind.Vector2 => new ModelField<Vector>(slot.Id, slot.Label,
                Properties.Vector2.WithRange(slot.Min, slot.Max).WithStep(step).WithDisplayScale(slot.DisplayScale).WithUnit(slot.Unit).WithFormat(slot.Format),
                default, drivable: true, transient: true, showInInspector: false, active: slot.Active) {
                TypedGetter = model => slot.ReadBase!(model).AsVector()
            },
            DriverValueKind.Bool => new ModelField<bool>(slot.Id, slot.Label, Properties.Boolean, false,
                drivable: true, transient: true, showInInspector: false, active: slot.Active) {
                TypedGetter = model => slot.ReadBase!(model).AsBool()
            },
            DriverValueKind.Color => new ModelField<Color>(slot.Id, slot.Label, Properties.Color, Colors.White,
                drivable: true, transient: true, showInInspector: false, active: slot.Active) {
                TypedGetter = model => slot.ReadBase!(model).AsColor()
            },
            DriverValueKind.String => new ModelField<string>(slot.Id, slot.Label, Properties.Text, string.Empty,
                drivable: true, transient: true, showInInspector: false, active: slot.Active) {
                TypedGetter = model => slot.ReadBase!(model).AsString()
            },
            DriverValueKind.Resource when slot.Constraint != null => new ModelField<ResourceReference?>(slot.Id, slot.Label,
                Properties.Resource(slot.Constraint), null, drivable: true, transient: true, showInInspector: false, active: slot.Active) {
                TypedGetter = model => slot.ReadBase!(model).AsResource()
            },
            _ => throw new NotSupportedException($"Unsupported driver slot kind '{slot.Kind}'.")
        };
    }
}

/// <summary>Declare once and reuse for registration, inspectors, bindings, and zero-boxing runtime reads.</summary>
public sealed record ModelField<T> : ModelField {
    public PropertyType<T> TypedType { get; internal init; }
    internal ModelField<T> WithType(PropertyType<T> type) => this with { Type = type, TypedType = type };
    public T DefaultValue { get; }
    internal Func<IDrivable, T>? TypedGetter { get; init; }
    internal Action<IDrivable, T>? TypedSetter { get; init; }

    public ModelField(
        string id,
        string label,
        PropertyType<T> type,
        T defaultValue,
        bool drivable = false,
        bool transient = false,
        bool showInInspector = true,
        bool exposable = true,
        Func<IDrivable, bool>? visible = null,
        Func<IDrivable, bool>? active = null,
        Func<IDrivable, bool>? persist = null,
        Func<IDrivable, bool>? useSlotUnits = null,
        DriverSlot? slot = null)
        : base(id, label, type) {
        TypedType = type;
        DefaultValue = defaultValue;
        Drivable = drivable;
        Transient = transient;
        ShowInInspector = showInInspector;
        Exposable = exposable;
        Visible = visible;
        Active = active;
        Persist = persist;
        UseSlotUnits = useSlotUnits;
        Slot = slot;
    }

    internal override bool HasGetter => TypedGetter != null;
    internal override bool HasSetter => TypedSetter != null;

    public T Read(IDrivable model) =>
        (TypedGetter ?? throw new InvalidOperationException($"Unbound field '{Id}'."))(model);

    public void Write(IDrivable model, T value) {
        if (!Accepts(value)) throw new ArgumentOutOfRangeException(nameof(value));
        (TypedSetter ?? throw new InvalidOperationException($"Field '{Id}' is read-only."))(model, value);
    }

    public bool Accepts(T value) => TypedType.IsValid(value);
    public T Normalize(T value) => TypedType.Normalize(value);

    public DriverValue ToSignal(T value) =>
        TypedType.Signal is { } signal
            ? signal.ToSignal(value)
            : throw new NotSupportedException($"Field '{Id}' does not support signals.");

    public T FromSignal(DriverValue value) =>
        TypedType.Signal is { } signal
            ? signal.FromSignal(value)
            : throw new NotSupportedException($"Field '{Id}' does not support signals.");

    public override object? DefaultObject => DefaultValue;
    public override object? ReadObject(IDrivable model) => Read(model);

    public override void WriteObject(IDrivable model, object? value) {
        if (value is T typed) Write(model, typed);
        else if (value is null && default(T) is null) Write(model, default!);
        else throw new ArgumentException($"Invalid value type for '{Id}'.", nameof(value));
    }

    public override bool AcceptsObject(object? value) => TypedType.ValidateBoxed(value);
    public override JsonNode? EncodeValue(IDrivable model) => TypedType.Encode(Read(model));
    public override void DecodeValue(IDrivable model, JsonNode? node) => Write(model, TypedType.Decode(node));

    public override DriverValue DefaultSignal => ToSignal(DefaultValue);
    public override DriverValue ReadSignal(IDrivable model) => ToSignal(Read(model));

    internal override DriverSlot CreateBoundDriverSlot() {
        var signal = TypedType.Signal ?? throw new InvalidOperationException($"Field '{Id}' cannot create a driver slot without a signal adapter.");
        var slot = Slot ?? TypedType.CreateDriverSlot(Id, Label)!;
        var getter = TypedGetter ?? throw new InvalidOperationException($"Unbound field '{Id}'.");
        return slot with {
            ReadBase = model => signal.ToSignal(getter(model)),
            Active = Active
        };
    }

    public override void WriteSignal(IDrivable model, DriverValue value) {
        if (!AcceptsSignal(value)) throw new ArgumentOutOfRangeException(nameof(value));
        Write(model, FromSignal(value));
    }

    public override bool AcceptsSignal(DriverValue value) {
        if (TypedType.Signal is not { } signal || value.Kind != signal.Kind) return false;
        if (value.Kind == DriverValueKind.Resource) {
            var constraint = Hints.Collection is { } member ? ResourceConstraint.CollectionOf(member) : Hints.File?.SlotType.Constraint;
            if (value.Constraint != constraint || constraint?.MayAccept(value.AsResource()) != true) return false;
        }
        return TypedType.IsValid(signal.FromSignal(value));
    }

    public override void CollectReferences(IDrivable model, Action<ContentReference> visit) {
        if (TypedType.References is { } refs && HasGetter)
            refs.Collect(Read(model), visit);
    }

    public override void RemapIds(IDrivable model, Func<Guid, Guid?> remap) {
        if (TypedType.References?.RemapIds is not { } fn || !HasGetter || !HasSetter) return;
        var current = Read(model);
        var next = fn(current, remap);
        if (!TypedType.ValuesEqual(current, next) && Accepts(next))
            Write(model, next);
    }

    public override void RemapFiles(IDrivable model, Func<FileReference?, FileReference?> remap) {
        if (TypedType.References?.RemapFiles is not { } fn || !HasGetter || !HasSetter) return;
        var current = Read(model);
        var next = fn(current, remap);
        if (!TypedType.ValuesEqual(current, next) && Accepts(next))
            Write(model, next);
    }

    public override IPropertyBinding CreateModelBinding(IDrivable model, IPropertyEditSession? editSession = null) =>
        new ModelBinding<T>(model, this, editSession);

    public override IPropertyBinding CreateMultiBinding(IReadOnlyList<IDrivable> targets, IPropertyEditSession? editSession = null) =>
        new MultiBinding<T>(targets, this, editSession);

    public override IPropertyBinding CreatePreviewBinding(object? initial, Action<object?>? onChanged = null, bool isReadOnly = false) {
        var init = initial is T t ? t : DefaultValue;
        return new PreviewBinding<T>(this, init, DefaultValue,
            onChanged == null ? null : v => onChanged(v), isReadOnly);
    }

    public override IPropertyBinding CreateOverrideBinding(
        object? defaultValue,
        Func<(bool HasOverride, object? Value)> read,
        Action<object?> write,
        Action clear,
        Action<Action>? subscribe = null,
        Action<Action>? unsubscribe = null,
        IPropertyEditSession? editSession = null,
        bool isReadOnly = false) {
        var def = defaultValue is T d ? d : DefaultValue;
        return new OverrideBinding<T>(this, def,
            () => {
                var (has, obj) = read();
                return (has, has && obj is T t ? t : def);
            },
            v => write(v),
            clear,
            subscribe,
            unsubscribe,
            editSession,
            isReadOnly);
    }

    /// <summary>Packs a scalar signal value into a <see cref="DriverValue"/> without snapshot boxing.</summary>
    public static DriverValue Pack(T value) {
        if (typeof(T) == typeof(double)) {
            double n = Unsafe.As<T, double>(ref value);
            if (!double.IsFinite(n)) throw new ArgumentOutOfRangeException(nameof(value));
            return DriverValue.FromNumber(n);
        }
        if (typeof(T) == typeof(Vector)) {
            var v = Unsafe.As<T, Vector>(ref value);
            if (!double.IsFinite(v.X) || !double.IsFinite(v.Y)) throw new ArgumentOutOfRangeException(nameof(value));
            return DriverValue.FromVector(v);
        }
        if (typeof(T) == typeof(bool)) return DriverValue.FromBool(Unsafe.As<T, bool>(ref value));
        if (typeof(T) == typeof(Color)) return DriverValue.FromColor(Unsafe.As<T, Color>(ref value));
        if (typeof(T) == typeof(string)) return DriverValue.FromString(Unsafe.As<T, string>(ref value));
        if (typeof(T) == typeof(int)) return DriverValue.FromNumber(Unsafe.As<T, int>(ref value));
        if (typeof(T) == typeof(Point)) {
            var p = Unsafe.As<T, Point>(ref value);
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) throw new ArgumentOutOfRangeException(nameof(value));
            return DriverValue.FromVector(new Vector(p.X, p.Y));
        }
        throw new NotSupportedException($"No scalar signal packing for '{typeof(T)}'.");
    }

    internal static T Unpack(DriverValue value) {
        if (typeof(T) == typeof(double)) {
            double n = value.AsNumber();
            return Unsafe.As<double, T>(ref n);
        }
        if (typeof(T) == typeof(Vector)) {
            var v = value.AsVector();
            return Unsafe.As<Vector, T>(ref v);
        }
        if (typeof(T) == typeof(bool)) {
            bool b = value.AsBool();
            return Unsafe.As<bool, T>(ref b);
        }
        if (typeof(T) == typeof(Color)) {
            var c = value.AsColor();
            return Unsafe.As<Color, T>(ref c);
        }
        if (typeof(T) == typeof(string)) {
            var s = value.AsString();
            return Unsafe.As<string, T>(ref s);
        }
        if (typeof(T) == typeof(int)) {
            int i = (int)Math.Round(value.AsNumber());
            return Unsafe.As<int, T>(ref i);
        }
        if (typeof(T) == typeof(Point)) {
            var v = value.AsVector();
            var p = new Point(v.X, v.Y);
            return Unsafe.As<Point, T>(ref p);
        }
        throw new NotSupportedException($"No scalar signal unpacking for '{typeof(T)}'.");
    }
}

/// <summary>Zero-reflection, zero-boxing hot-path driver value accessors.</summary>
public static class ModelFieldValues {
    public static T Get<T>(this IDriverValues values, ModelField<T> field) {
        var model = values.Model ?? throw new InvalidOperationException($"Driver values have no attached model for '{field.Id}'.");
        return values.Get(field, field.Read(model));
    }

    public static T Get<T>(this IDriverValues values, ModelField<T> field, T baseValue) {
        if (!field.Drivable || !values.HasDrivers)
            return baseValue;
        if (typeof(T) == typeof(double)) {
            double r = values.GetNumber(field.Id, Unsafe.As<T, double>(ref baseValue));
            return Unsafe.As<double, T>(ref r);
        }
        if (typeof(T) == typeof(Vector)) {
            var r = values.GetVector(field.Id, Unsafe.As<T, Vector>(ref baseValue));
            return Unsafe.As<Vector, T>(ref r);
        }
        if (typeof(T) == typeof(bool)) {
            bool r = values.GetBool(field.Id, Unsafe.As<T, bool>(ref baseValue));
            return Unsafe.As<bool, T>(ref r);
        }
        if (typeof(T) == typeof(Color)) {
            var r = values.GetColor(field.Id, Unsafe.As<T, Color>(ref baseValue));
            return Unsafe.As<Color, T>(ref r);
        }
        if (typeof(T) == typeof(string)) {
            var r = values.GetString(field.Id, Unsafe.As<T, string>(ref baseValue));
            return Unsafe.As<string, T>(ref r);
        }
        if (typeof(T) == typeof(int)) {
            double r = values.GetNumber(field.Id, Unsafe.As<T, int>(ref baseValue));
            int i = (int)Math.Round(r);
            return Unsafe.As<int, T>(ref i);
        }
        if (typeof(T) == typeof(Point)) {
            var p = Unsafe.As<T, Point>(ref baseValue);
            var v = values.GetVector(field.Id, new Vector(p.X, p.Y));
            var r = new Point(v.X, v.Y);
            return Unsafe.As<Point, T>(ref r);
        }
        if (field.TypedType.Signal is { } signal) {
            var basis = signal.ToSignal(baseValue);
            var driven = signal.Kind switch {
                DriverValueKind.Number => DriverValue.FromNumber(values.GetNumber(field.Id, basis.AsNumber())),
                DriverValueKind.Vector2 => DriverValue.FromVector(values.GetVector(field.Id, basis.AsVector())),
                DriverValueKind.Bool => DriverValue.FromBool(values.GetBool(field.Id, basis.AsBool())),
                DriverValueKind.Color => DriverValue.FromColor(values.GetColor(field.Id, basis.AsColor())),
                DriverValueKind.Resource => values.GetResource(field.Id, basis),
                _ => DriverValue.FromString(values.GetString(field.Id, basis.AsString()))
            };
            return signal.FromSignal(driven);
        }
        return baseValue;
    }
}
