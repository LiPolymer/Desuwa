using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Driving;

namespace Desuwa.Framework.Plugins;

public sealed record FieldChoice(string Id, string Label);

public delegate (Control Editor, Action<T> Sync) PropertyEditor<T>(T value, Action<T> commit, IServiceProvider? services);

/// <summary>Non-signal properties provide their own structured storage and native editor.</summary>
public sealed record PropertyCodec<T>(Func<T, JsonObject> Encode, Func<JsonObject, T> Decode, PropertyEditor<T> Editor);

/// <summary>Stable field metadata. The registered copy also carries the model accessors.</summary>
public record ModelField {
    internal ModelField(string id, string label, DriverValue initial, double min = -DriverMath.MaxAmount,
        double max = DriverMath.MaxAmount, double step = .1, double DisplayScale = 1, bool Drivable = false) {
        Id = id;
        Label = label;
        Default = initial;
        Min = min;
        Max = max;
        Step = step;
        this.DisplayScale = DisplayScale;
        this.Drivable = Drivable;
    }

    public string Id { get; internal init; }
    public string Label { get; }
    public DriverValue Default { get; }
    public double Min { get; }
    public double Max { get; }
    public double Step { get; }
    public double DisplayScale { get; }
    public bool Drivable { get; }
    public bool Transient { get; init; }
    public bool ShowInInspector { get; init; } = true;
    public ImmutableArray<FieldChoice> Choices { get; internal init; } = [];
    public Func<IDrivable, bool>? Visible { get; internal init; }
    public Func<IDrivable, bool>? Active { get; internal init; }
    public Func<IDrivable, bool>? UseSlotUnits { get; internal init; }
    public DriverSlot? Slot { get; internal init; }
    internal PropertyEditor<DriverValue>? Editor { get; init; }
    internal Func<DriverValue, bool>? ValidateValue { get; init; }
    internal Func<IDrivable, DriverValue>? Getter { get; init; }
    internal Action<IDrivable, DriverValue>? Setter { get; init; }
    public DriverValue Read(IDrivable model) => (Getter ?? throw new InvalidOperationException($"Unbound field '{Id}'."))(model);
    public void Write(IDrivable model, DriverValue value) {
        if (!Accepts(value)) throw new ArgumentOutOfRangeException(nameof(value));
        (Setter ?? throw new InvalidOperationException($"No editor for '{Id}'."))(model, value);
    }

    internal static void ValidateKey(string key) {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key.Contains('/') || key.StartsWith('$')) throw new ArgumentException($"Invalid field key '{key}'.");
    }

    internal void Validate() {
        ValidateKey(Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(Label);
        if (!Accepts(Default) || !double.IsFinite(Min) || !double.IsFinite(Max) || Min > Max ||
            !double.IsFinite(Step) || Step <= 0 || !double.IsFinite(DisplayScale) || DisplayScale <= 0 ||
            Choices.Length > 0 && Default.Kind != DriverValueKind.String ||
            Choices.Any(c => string.IsNullOrWhiteSpace(c.Id)) || Choices.DistinctBy(c => c.Id).Count() != Choices.Length ||
            !Drivable && (Slot != null || Active != null) ||
            Slot != null && (Slot.Id != Id || Slot.Kind != Default.Kind || Slot.Active != null || Slot.ReadBase != null))
            throw new ArgumentException($"Invalid model field '{Id}'.");
    }

    public bool Accepts(DriverValue value) {
        if (value.Kind != Default.Kind || value.IsSnapshot != Default.IsSnapshot) return false;
        if (ValidateValue != null && !ValidateValue(value)) return false;
        if (value.Kind == DriverValueKind.Vector2) {
            var v = value.AsVector();
            return DriverMath.IsFiniteInRange(v.X, Min, Max) && DriverMath.IsFiniteInRange(v.Y, Min, Max);
        }
        if (Choices.Length == 0)
            return value.Kind != DriverValueKind.Number || DriverMath.IsFiniteInRange(value.AsNumber(), Min, Max);
        foreach (var choice in Choices)
            if (value.Kind == DriverValueKind.String && value.AsString() == choice.Id) return true;
        return false;
    }
}

/// <summary>Declare once and reuse for registration, inspectors and runtime reads. Missing keys leave model initializers intact.</summary>
public sealed record ModelField<T> : ModelField {
    public ModelField(string Id, string Label, T Default,
        double Min = -DriverMath.MaxAmount, double Max = DriverMath.MaxAmount, double Step = .1,
        ImmutableArray<FieldChoice> Choices = default, Func<IDrivable, bool>? Visible = null,
        Func<IDrivable, bool>? UseSlotUnits = null, double DisplayScale = 1, bool Drivable = false,
        bool Transient = false, bool ShowInInspector = true, Func<IDrivable, bool>? Active = null, DriverSlot? Slot = null)
        : base(Id, Label, Pack(Default), Min, Max, Step, DisplayScale, Drivable) {
        this.Choices = Choices.IsDefault ? [] : Choices;
        this.Visible = Visible;
        this.UseSlotUnits = UseSlotUnits;
        this.Transient = Transient;
        this.ShowInInspector = ShowInInspector;
        this.Active = Active;
        this.Slot = Slot;
    }

    readonly PropertyCodec<T>? _codec;

    public ModelField(string id, string label, T initial, PropertyCodec<T> codec,
        bool transient = false, bool showInInspector = true)
        : base(id, label, DriverValue.Snapshot(codec.Encode(initial))) {
        _codec = codec;
        Transient = transient;
        ShowInInspector = showInInspector;
        ValidateValue = value => {
            try { Decode(value); return true; }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or FormatException) {
                return false;
            }
        };
        Editor = (value, commit, services) => {
            var (editor, sync) = codec.Editor(Decode(value), v => commit(Encode(v)), services);
            return (editor, v => sync(Decode(v)));
        };
    }

    public ModelField<T> WithEditor(PropertyEditor<T> editor) => this with {
        Editor = (value, commit, services) => {
            var (control, sync) = editor(Decode(value), v => commit(Encode(v)), services);
            return (control, v => sync(Decode(v)));
        }
    };

    public T DefaultValue => Decode(Default);
    internal DriverValue Encode(T value) => _codec == null ? Pack(value) : DriverValue.Snapshot(_codec.Encode(value));
    internal T Decode(DriverValue value) => _codec == null ? Unpack(value) : _codec.Decode(value.ReadSnapshot());

    public static DriverValue Pack(T value) {
        if (typeof(T) == typeof(double)) {
            double n = (double)(object)value!;
            if (!double.IsFinite(n)) throw new ArgumentOutOfRangeException(nameof(value));
            return DriverValue.FromNumber(n);
        }
        if (typeof(T) == typeof(Vector)) {
            var v = (Vector)(object)value!;
            if (!double.IsFinite(v.X) || !double.IsFinite(v.Y)) throw new ArgumentOutOfRangeException(nameof(value));
            return DriverValue.FromVector(v);
        }
        if (typeof(T) == typeof(bool)) return DriverValue.FromBool((bool)(object)value!);
        if (typeof(T) == typeof(Color)) return DriverValue.FromColor((Color)(object)value!);
        if (typeof(T) == typeof(string)) return DriverValue.FromString((string)(object)value!);
        throw new NotSupportedException($"No scalar field codec for '{typeof(T)}'.");
    }

    internal static T Unpack(DriverValue value) {
        if (typeof(T) == typeof(double)) return (T)(object)value.AsNumber();
        if (typeof(T) == typeof(Vector)) return (T)(object)value.AsVector();
        if (typeof(T) == typeof(bool)) return (T)(object)value.AsBool();
        if (typeof(T) == typeof(Color)) return (T)(object)value.AsColor();
        return (T)(object)value.AsString();
    }
}

public static class ModelFieldValues {
    public static T Get<T>(this IDriverValues values, ModelField<T> field, T baseValue) {
        if (typeof(T) == typeof(double)) return (T)(object)values.GetNumber(field.Id, (double)(object)baseValue!);
        if (typeof(T) == typeof(Vector)) return (T)(object)values.GetVector(field.Id, (Vector)(object)baseValue!);
        if (typeof(T) == typeof(bool)) return (T)(object)values.GetBool(field.Id, (bool)(object)baseValue!);
        if (typeof(T) == typeof(Color)) return (T)(object)values.GetColor(field.Id, (Color)(object)baseValue!);
        return (T)(object)values.GetString(field.Id, (string)(object)baseValue!);
    }
}
