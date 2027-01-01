using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;

namespace Desuwa.Framework.Plugins;

public sealed record FieldChoice(string Id, string Label);

/// <summary>Pure-data serialization codec for a property value. Never carries UI controls.</summary>
public sealed record PropertyCodec<T>(
    Func<T, JsonNode?> Encode,
    Func<JsonNode?, T> Decode);

public sealed record NumberHints(
    double Min = -DriverMath.MaxAmount,
    double Max = DriverMath.MaxAmount,
    double Step = 0.1,
    double? LargeStep = null,
    double? DragStep = null,
    double DisplayScale = 1,
    string Unit = "",
    string Format = "0.###",
    bool IsInteger = false,
    bool Clamp = true,
    bool AllowRatioLock = false,
    double? MinAmount = null,
    double? MaxAmount = null,
    double? DefaultAmount = null);

public sealed record ChoiceHints(ImmutableArray<FieldChoice> Choices);

public sealed record TextHints(
    bool Multiline = false,
    string? Placeholder = null,
    bool Monospace = false) {
    public ImmutableArray<TemplateSuggestion> Suggestions { get; init; }
    public ImmutableArray<TemplateDialect> Dialects { get; init; }
    public bool IsTemplate => !Suggestions.IsDefault || !Dialects.IsDefaultOrEmpty;
}

public sealed record FileHints(FileSlotType SlotType);

// Identity, not a global name. Derived property types share the key through record copies.
public abstract class PropertyEditorKey {
    private protected PropertyEditorKey() { }
}

public sealed class PropertyEditorKey<T> : PropertyEditorKey;

/// <summary>Pure-data UI descriptor consumed by <c>Desuwa.Framework.Editing.EditorRegistry</c>.</summary>
public sealed record PropertyHints(
    PropertyEditorKey? EditorKey = null,
    NumberHints? Number = null,
    ChoiceHints? Choice = null,
    TextHints? Text = null,
    FileHints? File = null,
    bool IsOptional = false,
    PropertyType? InnerType = null,
    object? EnabledDefault = null,
    ResourceConstraint? Collection = null) {
    public ResourceConstraint? CollectionMember => Collection ?? File?.SlotType.Constraint?.CollectionMember;
}

/// <summary>Bridges a signal-compatible <see cref="PropertyType{T}"/> to <see cref="DriverValue"/> and <see cref="DriverSlot"/>.</summary>
public sealed record SignalAdapter<T>(
    DriverValueKind Kind,
    Func<T, DriverValue> ToSignal,
    Func<DriverValue, T> FromSignal,
    Func<string, string, PropertyHints, DriverSlot>? CreateSlot = null);

public enum ReferenceKind {
    Asset,
    File,
    Variable,
    Prefab,
    Port
}

public readonly record struct ContentReference(
    ReferenceKind Kind,
    Guid? TargetId = null,
    AssetId? AssetId = null,
    FileReference? File = null,
    FileSlotType? FileSlotType = null,
    string? SlotName = null);

/// <summary>Discovers and remaps external/internal references stored inside a property value.</summary>
public sealed record ReferenceAdapter<T>(
    Action<T, Action<ContentReference>> Collect,
    Func<T, Func<Guid, Guid?>, T>? RemapIds = null,
    Func<T, Func<FileReference?, FileReference?>, T>? RemapFiles = null);

/// <summary>Non-generic base descriptor for a composable property type (pure content model, no UI controls).</summary>
public abstract record PropertyType {
    private protected PropertyType() { }

    public abstract Type ValueType { get; }
    public PropertyHints Hints { get; init; } = new();
    public bool SupportsSignal => SignalKind.HasValue;
    public abstract DriverValueKind? SignalKind { get; }
    public abstract bool HasReferences { get; }

    public abstract JsonNode? EncodeBoxed(object? value);
    public abstract object? DecodeBoxed(JsonNode? node);
    public abstract bool ValidateBoxed(object? value);
    public abstract object? CoerceBoxed(object? value);
    public abstract bool EqualsBoxed(object? a, object? b);
    public abstract DriverValue ToSignalBoxed(object? value);
    public abstract object? FromSignalBoxed(DriverValue signal);
    public abstract void CollectReferencesBoxed(object? value, Action<ContentReference> visit);
    public abstract object? RemapIdsBoxed(object? value, Func<Guid, Guid?> remap);
    public abstract object? RemapFilesBoxed(object? value, Func<FileReference?, FileReference?> remap);
    public abstract DriverSlot? CreateDriverSlot(string id, string label);
    internal abstract IPropertyBinding CreateOptionalInnerBinding(IPropertyBinding outer, object? fallbackDefault);
    internal abstract object? DefaultInstance();
    internal abstract void Validate();
}

/// <summary>
/// Composable descriptor defining how values of CLR type <typeparamref name="T"/> are encoded,
/// validated, compared, edited (via pure-data hints), driven (via optional signal adapter),
/// and tracked for references. Requires no global type registry ID.
/// </summary>
public sealed record PropertyType<T> : PropertyType {
    public PropertyCodec<T> Codec { get; init; }
    public Func<T, bool>? Validator { get; init; }
    public Func<T, T>? Coerce { get; init; }
    public IEqualityComparer<T> Comparer { get; init; }
    public SignalAdapter<T>? Signal { get; init; }
    public ReferenceAdapter<T>? References { get; init; }

    public PropertyType(
        PropertyCodec<T> codec,
        PropertyHints? hints = null,
        Func<T, bool>? validator = null,
        Func<T, T>? coerce = null,
        IEqualityComparer<T>? comparer = null,
        SignalAdapter<T>? signal = null,
        ReferenceAdapter<T>? references = null) {
        ArgumentNullException.ThrowIfNull(codec);
        Codec = codec;
        Hints = hints ?? new PropertyHints();
        Validator = validator;
        Coerce = coerce;
        Comparer = comparer ?? EqualityComparer<T>.Default;
        Signal = signal;
        References = references;
    }

    public override Type ValueType => typeof(T);
    public override DriverValueKind? SignalKind => Signal?.Kind;
    public override bool HasReferences => References != null;

    public bool IsValid(T value) => Validator == null || Validator(value);
    public T Normalize(T value) => Coerce != null ? Coerce(value) : value;
    public bool ValuesEqual(T a, T b) => Comparer.Equals(a, b);

    public JsonNode? Encode(T value) {
        if (!IsValid(value))
            throw new JsonException($"Invalid value for property type '{typeof(T).Name}'.");
        return Codec.Encode(value);
    }

    public T Decode(JsonNode? node) {
        var value = Codec.Decode(node);
        if (!IsValid(value))
            throw new JsonException($"Decoded value failed validation for '{typeof(T).Name}'.");
        return value;
    }

    public override JsonNode? EncodeBoxed(object? value) => Encode(Unbox(value));
    public override object? DecodeBoxed(JsonNode? node) => Decode(node);
    public override bool ValidateBoxed(object? value) => TryUnbox(value, out var typed) && IsValid(typed);
    public override object? CoerceBoxed(object? value) => TryUnbox(value, out var typed) ? Normalize(typed) : value;
    public override bool EqualsBoxed(object? a, object? b) =>
        TryUnbox(a, out var ta) && TryUnbox(b, out var tb) && ValuesEqual(ta, tb);

    public override DriverValue ToSignalBoxed(object? value) {
        if (Signal == null)
            throw new NotSupportedException($"Property type '{typeof(T).Name}' does not support signals.");
        return Signal.ToSignal(Unbox(value));
    }

    public override object? FromSignalBoxed(DriverValue signal) {
        if (Signal == null)
            throw new NotSupportedException($"Property type '{typeof(T).Name}' does not support signals.");
        return Signal.FromSignal(signal);
    }

    public override void CollectReferencesBoxed(object? value, Action<ContentReference> visit) {
        if (References != null && TryUnbox(value, out var typed))
            References.Collect(typed, visit);
    }

    public override object? RemapIdsBoxed(object? value, Func<Guid, Guid?> remap) =>
        References?.RemapIds is { } fn && TryUnbox(value, out var typed) ? fn(typed, remap) : value;

    public override object? RemapFilesBoxed(object? value, Func<FileReference?, FileReference?> remap) =>
        References?.RemapFiles is { } fn && TryUnbox(value, out var typed) ? fn(typed, remap) : value;

    public override DriverSlot? CreateDriverSlot(string id, string label) {
        if (Signal == null) return null;
        if (Signal.CreateSlot != null) return Signal.CreateSlot(id, label, Hints);
        var num = Hints.Number;
        double min = num?.Min ?? -DriverMath.MaxAmount;
        double max = num?.Max ?? DriverMath.MaxAmount;
        double scale = num?.DisplayScale ?? 1;
        double step = (num?.Step ?? 0.1) * scale;
        double large = num?.LargeStep is { } ls ? ls * scale : step * 10;
        double drag = num?.DragStep is { } ds ? ds * scale : step;
        string unit = num?.Unit ?? string.Empty;
        string format = num?.Format ?? "0.##";
        bool clamp = num?.Clamp ?? true;
        return Signal.Kind switch {
            DriverValueKind.Number => DriverSlot.Number(id, label, min, max, unit, clamp, scale,
                minAmount: num?.MinAmount, maxAmount: num?.MaxAmount, defaultAmount: num?.DefaultAmount ?? 10,
                smallChange: step, largeChange: large, dragStep: drag, format: format),
            DriverValueKind.Vector2 => DriverSlot.Vector2(id, label, min, max, unit, scale, step, format) with {
                Clamp = clamp,
                LargeChange = large,
                DragStep = drag,
                MinAmount = num?.MinAmount ?? DriverSlot.Vector2(id, label, min, max, unit, scale, step, format).MinAmount,
                MaxAmount = num?.MaxAmount ?? DriverSlot.Vector2(id, label, min, max, unit, scale, step, format).MaxAmount,
                DefaultAmount = num?.DefaultAmount ?? 10
            },
            DriverValueKind.Bool => DriverSlot.Bool(id, label),
            DriverValueKind.Color => DriverSlot.Color(id, label),
            DriverValueKind.String => DriverSlot.String(id, label),
            _ => throw new NotSupportedException($"Unsupported signal kind '{Signal.Kind}'.")
        };
    }

    internal override IPropertyBinding CreateOptionalInnerBinding(IPropertyBinding outer, object? fallbackDefault) {
        var fallback = TryUnbox(fallbackDefault, out var typed) ? typed : CreateDefaultValue();
        var innerField = new ModelField<T>(outer.Field.Id, outer.Field.Label, this, fallback);
        return new OptionalInnerBinding<T>(outer, innerField, fallback);
    }

    internal override object? DefaultInstance() => CreateDefaultValue();

    T CreateDefaultValue() {
        if (Hints.Choice is { Choices.Length: > 0 } choices)
            return Decode(JsonValue.Create(choices.Choices[0].Id));
        if (typeof(T) == typeof(string))
            return (T)(object)string.Empty;
        return Normalize(default!);
    }

    internal override void Validate() {
        if (Hints.Number is { } num) {
            if (!double.IsFinite(num.Min) && !double.IsNegativeInfinity(num.Min) ||
                !double.IsFinite(num.Max) && !double.IsPositiveInfinity(num.Max) ||
                num.Min > num.Max || !double.IsFinite(num.Step) || num.Step <= 0 ||
                !double.IsFinite(num.DisplayScale) || num.DisplayScale <= 0)
                throw new ArgumentException($"Invalid numeric hints on property type '{typeof(T).Name}'.");
        }
        if (Hints.Choice is { Choices: var choices } && !choices.IsDefaultOrEmpty) {
            if (choices.Any(c => string.IsNullOrWhiteSpace(c.Id)) ||
                choices.DistinctBy(c => c.Id, StringComparer.Ordinal).Count() != choices.Length)
                throw new ArgumentException($"Invalid choices on property type '{typeof(T).Name}'.");
        }
    }

    static bool TryUnbox(object? value, out T typed) {
        if (value is T t) {
            typed = t;
            return true;
        }
        if (value is null && default(T) is null) {
            typed = default!;
            return true;
        }
        typed = default!;
        return false;
    }

    static T Unbox(object? value) => TryUnbox(value, out var typed)
        ? typed
        : throw new ArgumentException($"Expected value of type '{typeof(T).Name}', got '{value?.GetType().Name ?? "null"}'.");

    // --- Fluent derivation ---

    public PropertyType<T> WithValidator(Func<T, bool> validator) {
        ArgumentNullException.ThrowIfNull(validator);
        var prev = Validator;
        return this with { Validator = prev == null ? validator : v => prev(v) && validator(v) };
    }

    public PropertyType<T> WithCoerce(Func<T, T> coerce) {
        ArgumentNullException.ThrowIfNull(coerce);
        var prev = Coerce;
        return this with { Coerce = prev == null ? coerce : v => coerce(prev(v)) };
    }

    public PropertyType<T> WithComparer(IEqualityComparer<T> comparer) {
        ArgumentNullException.ThrowIfNull(comparer);
        return this with { Comparer = comparer };
    }

    public PropertyType<T> WithHints(Func<PropertyHints, PropertyHints> update) {
        ArgumentNullException.ThrowIfNull(update);
        return this with { Hints = update(Hints) };
    }

    public PropertyType<T> WithEditorKey(PropertyEditorKey<T>? editorKey) =>
        this with { Hints = Hints with { EditorKey = editorKey } };

    public PropertyType<T> WithSignal(SignalAdapter<T>? signal) =>
        this with { Signal = signal };

    public PropertyType<T> WithoutSignal() =>
        this with { Signal = null };

    public PropertyType<T> WithReferences(ReferenceAdapter<T>? references) =>
        this with { References = references };
}

public static class PropertyTypeExtensions {
    // --- Double numeric derivations ---

    public static PropertyType<double> WithRange(this PropertyType<double> type, double min, double max, bool? clamp = null) {
        if (min > max) throw new ArgumentOutOfRangeException(nameof(min));
        var num = (type.Hints.Number ?? new NumberHints()) with {
            Min = min,
            Max = max,
            Clamp = clamp ?? type.Hints.Number?.Clamp ?? true
        };
        return type with {
            Hints = type.Hints with { Number = num },
            Validator = v => double.IsFinite(v) && (!num.Clamp || (v >= min && v <= max)),
            Coerce = num.Clamp
                ? v => double.IsFinite(v) ? Math.Clamp(v, min, max) : Math.Clamp(0, min, max)
                : v => double.IsFinite(v) ? v : 0
        };
    }

    public static PropertyType<double> WithStep(this PropertyType<double> type, double step, double? largeStep = null, double? dragStep = null) {
        if (!double.IsFinite(step) || step <= 0) throw new ArgumentOutOfRangeException(nameof(step));
        var num = (type.Hints.Number ?? new NumberHints()) with {
            Step = step,
            LargeStep = largeStep ?? type.Hints.Number?.LargeStep,
            DragStep = dragStep ?? type.Hints.Number?.DragStep
        };
        return type with { Hints = type.Hints with { Number = num } };
    }

    public static PropertyType<double> WithUnit(this PropertyType<double> type, string unit) =>
        type with { Hints = type.Hints with { Number = (type.Hints.Number ?? new NumberHints()) with { Unit = unit ?? string.Empty } } };

    public static PropertyType<double> WithDisplayScale(this PropertyType<double> type, double displayScale) {
        if (!double.IsFinite(displayScale) || displayScale <= 0) throw new ArgumentOutOfRangeException(nameof(displayScale));
        return type with { Hints = type.Hints with { Number = (type.Hints.Number ?? new NumberHints()) with { DisplayScale = displayScale } } };
    }

    public static PropertyType<double> WithFormat(this PropertyType<double> type, string format) =>
        type with { Hints = type.Hints with { Number = (type.Hints.Number ?? new NumberHints()) with { Format = format } } };

    public static PropertyType<double> WithClamp(this PropertyType<double> type, bool clamp) {
        var num = (type.Hints.Number ?? new NumberHints()) with { Clamp = clamp };
        return type.WithRange(num.Min, num.Max, clamp);
    }

    public static PropertyType<double> WithDriverAmount(this PropertyType<double> type, double? minAmount = null, double? maxAmount = null, double? defaultAmount = null) {
        var num = (type.Hints.Number ?? new NumberHints()) with {
            MinAmount = minAmount ?? type.Hints.Number?.MinAmount,
            MaxAmount = maxAmount ?? type.Hints.Number?.MaxAmount,
            DefaultAmount = defaultAmount ?? type.Hints.Number?.DefaultAmount
        };
        return type with { Hints = type.Hints with { Number = num } };
    }

    // --- Integer numeric derivations ---

    public static PropertyType<int> WithRange(this PropertyType<int> type, int min, int max, bool? clamp = null) {
        if (min > max) throw new ArgumentOutOfRangeException(nameof(min));
        var num = (type.Hints.Number ?? new NumberHints(IsInteger: true, Step: 1, Format: "0")) with {
            Min = min,
            Max = max,
            IsInteger = true,
            Clamp = clamp ?? type.Hints.Number?.Clamp ?? true
        };
        return type with {
            Hints = type.Hints with { Number = num },
            Validator = v => !num.Clamp || (v >= min && v <= max),
            Coerce = num.Clamp ? v => Math.Clamp(v, min, max) : null,
            Signal = type.Signal == null ? null : new SignalAdapter<int>(
                DriverValueKind.Number,
                static v => DriverValue.FromNumber(v),
                v => num.Clamp ? Math.Clamp((int)Math.Round(v.AsNumber()), min, max) : (int)Math.Round(v.AsNumber()))
        };
    }

    public static PropertyType<int> WithStep(this PropertyType<int> type, int step, int? largeStep = null, double? dragStep = null) {
        if (step <= 0) throw new ArgumentOutOfRangeException(nameof(step));
        if (dragStep.HasValue && (!double.IsFinite(dragStep.Value) || dragStep.Value <= 0))
            throw new ArgumentOutOfRangeException(nameof(dragStep));
        var num = (type.Hints.Number ?? new NumberHints(IsInteger: true, Step: 1, Format: "0")) with {
            Step = step,
            LargeStep = largeStep ?? type.Hints.Number?.LargeStep,
            DragStep = dragStep ?? step,
            IsInteger = true
        };
        return type with { Hints = type.Hints with { Number = num } };
    }

    public static PropertyType<int> WithDriverAmount(this PropertyType<int> type, double? minAmount = null, double? maxAmount = null, double? defaultAmount = null) {
        var num = (type.Hints.Number ?? new NumberHints(IsInteger: true, Step: 1, Format: "0")) with {
            MinAmount = minAmount ?? type.Hints.Number?.MinAmount,
            MaxAmount = maxAmount ?? type.Hints.Number?.MaxAmount,
            DefaultAmount = defaultAmount ?? type.Hints.Number?.DefaultAmount
        };
        return type with { Hints = type.Hints with { Number = num } };
    }

    public static PropertyType<int> WithUnit(this PropertyType<int> type, string unit) =>
        type with { Hints = type.Hints with { Number = (type.Hints.Number ?? new NumberHints(IsInteger: true, Step: 1, Format: "0")) with { Unit = unit ?? string.Empty } } };

    // --- Vector2 numeric derivations ---

    public static PropertyType<Vector> WithRange(this PropertyType<Vector> type, double min, double max, bool? clamp = null) {
        if (min > max) throw new ArgumentOutOfRangeException(nameof(min));
        var num = (type.Hints.Number ?? new NumberHints()) with {
            Min = min,
            Max = max,
            Clamp = clamp ?? type.Hints.Number?.Clamp ?? true
        };
        return type with {
            Hints = type.Hints with { Number = num },
            Validator = v => double.IsFinite(v.X) && double.IsFinite(v.Y) &&
                (!num.Clamp || (v.X >= min && v.X <= max && v.Y >= min && v.Y <= max)),
            Coerce = num.Clamp
                ? v => new Vector(
                    double.IsFinite(v.X) ? Math.Clamp(v.X, min, max) : Math.Clamp(0, min, max),
                    double.IsFinite(v.Y) ? Math.Clamp(v.Y, min, max) : Math.Clamp(0, min, max))
                : v => new Vector(double.IsFinite(v.X) ? v.X : 0, double.IsFinite(v.Y) ? v.Y : 0)
        };
    }

    public static PropertyType<Vector> WithStep(this PropertyType<Vector> type, double step, double? largeStep = null, double? dragStep = null) {
        if (!double.IsFinite(step) || step <= 0) throw new ArgumentOutOfRangeException(nameof(step));
        var num = (type.Hints.Number ?? new NumberHints()) with {
            Step = step,
            LargeStep = largeStep ?? type.Hints.Number?.LargeStep,
            DragStep = dragStep ?? type.Hints.Number?.DragStep
        };
        return type with { Hints = type.Hints with { Number = num } };
    }

    public static PropertyType<Vector> WithUnit(this PropertyType<Vector> type, string unit) =>
        type with { Hints = type.Hints with { Number = (type.Hints.Number ?? new NumberHints()) with { Unit = unit ?? string.Empty } } };

    public static PropertyType<Vector> WithDisplayScale(this PropertyType<Vector> type, double displayScale) {
        if (!double.IsFinite(displayScale) || displayScale <= 0) throw new ArgumentOutOfRangeException(nameof(displayScale));
        return type with { Hints = type.Hints with { Number = (type.Hints.Number ?? new NumberHints()) with { DisplayScale = displayScale } } };
    }

    public static PropertyType<Vector> WithFormat(this PropertyType<Vector> type, string format) =>
        type with { Hints = type.Hints with { Number = (type.Hints.Number ?? new NumberHints()) with { Format = format } } };

    public static PropertyType<Vector> WithRatioLock(this PropertyType<Vector> type, bool allow = true) =>
        type with { Hints = type.Hints with { Number = (type.Hints.Number ?? new NumberHints()) with { AllowRatioLock = allow } } };

    public static PropertyType<Vector> WithDriverAmount(this PropertyType<Vector> type, double? minAmount = null, double? maxAmount = null, double? defaultAmount = null) {
        var num = (type.Hints.Number ?? new NumberHints()) with {
            MinAmount = minAmount ?? type.Hints.Number?.MinAmount,
            MaxAmount = maxAmount ?? type.Hints.Number?.MaxAmount,
            DefaultAmount = defaultAmount ?? type.Hints.Number?.DefaultAmount
        };
        return type with { Hints = type.Hints with { Number = num } };
    }

    // --- Point numeric derivations ---

    public static PropertyType<Point> WithRange(this PropertyType<Point> type, double min, double max, bool? clamp = null) {
        if (min > max) throw new ArgumentOutOfRangeException(nameof(min));
        var num = (type.Hints.Number ?? new NumberHints()) with {
            Min = min,
            Max = max,
            Clamp = clamp ?? type.Hints.Number?.Clamp ?? true
        };
        return type with {
            Hints = type.Hints with { Number = num },
            Validator = p => double.IsFinite(p.X) && double.IsFinite(p.Y) &&
                (!num.Clamp || (p.X >= min && p.X <= max && p.Y >= min && p.Y <= max)),
            Coerce = num.Clamp
                ? p => new Point(
                    double.IsFinite(p.X) ? Math.Clamp(p.X, min, max) : Math.Clamp(0, min, max),
                    double.IsFinite(p.Y) ? Math.Clamp(p.Y, min, max) : Math.Clamp(0, min, max))
                : p => new Point(double.IsFinite(p.X) ? p.X : 0, double.IsFinite(p.Y) ? p.Y : 0)
        };
    }

    public static PropertyType<Point> WithStep(this PropertyType<Point> type, double step) {
        if (!double.IsFinite(step) || step <= 0) throw new ArgumentOutOfRangeException(nameof(step));
        return type with { Hints = type.Hints with { Number = (type.Hints.Number ?? new NumberHints()) with { Step = step } } };
    }

    public static PropertyType<Point> WithUnit(this PropertyType<Point> type, string unit) =>
        type with { Hints = type.Hints with { Number = (type.Hints.Number ?? new NumberHints()) with { Unit = unit ?? string.Empty } } };

    public static PropertyType<Point> WithDisplayScale(this PropertyType<Point> type, double displayScale) {
        if (!double.IsFinite(displayScale) || displayScale <= 0) throw new ArgumentOutOfRangeException(nameof(displayScale));
        return type with { Hints = type.Hints with { Number = (type.Hints.Number ?? new NumberHints()) with { DisplayScale = displayScale } } };
    }

    // --- Text & Choice derivations ---

    public static PropertyType<string> WithChoices(this PropertyType<string> type, params FieldChoice[] choices) =>
        type.WithChoices((IEnumerable<FieldChoice>)choices);

    public static PropertyType<string> WithChoices(this PropertyType<string> type, IEnumerable<FieldChoice> choices) {
        var array = choices.ToImmutableArray();
        var set = array.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        return type with {
            Hints = type.Hints with { Choice = new ChoiceHints(array) },
            Validator = v => v != null && set.Contains(v)
        };
    }

    public static PropertyType<string> WithMultiline(this PropertyType<string> type, bool multiline = true) =>
        type with { Hints = type.Hints with { Text = (type.Hints.Text ?? new TextHints()) with { Multiline = multiline } } };

    public static PropertyType<string> WithPlaceholder(this PropertyType<string> type, string? placeholder) =>
        type with { Hints = type.Hints with { Text = (type.Hints.Text ?? new TextHints()) with { Placeholder = placeholder } } };

    public static PropertyType<string> WithMonospace(this PropertyType<string> type, bool monospace = true) =>
        type with { Hints = type.Hints with { Text = (type.Hints.Text ?? new TextHints()) with { Monospace = monospace } } };

    public static PropertyType<string> WithTemplateDialect(this PropertyType<string> type, TemplateDialect dialect) {
        ArgumentNullException.ThrowIfNull(dialect);
        var text = type.Hints.Text ?? new TextHints();
        var next = text.Dialects.IsDefault ? [dialect] : text.Dialects.Add(dialect);
        return type with { Hints = type.Hints with { Text = text with { Dialects = next } } };
    }

    public static PropertyType<string> NonEmpty(this PropertyType<string> type) =>
        type.WithValidator(static s => !string.IsNullOrWhiteSpace(s));

    // --- Enum label derivation ---

    public static PropertyType<TEnum> WithLabels<TEnum>(this PropertyType<TEnum> type, params (TEnum Value, string Label)[] labels)
        where TEnum : struct, Enum {
        var map = labels.ToDictionary(pair => pair.Value, pair => pair.Label);
        return type.WithLabels(v => map.TryGetValue(v, out var label) ? label : v.ToString());
    }

    public static PropertyType<TEnum> WithLabels<TEnum>(this PropertyType<TEnum> type, Func<TEnum, string> labelOf)
        where TEnum : struct, Enum {
        ArgumentNullException.ThrowIfNull(labelOf);
        var values = Enum.GetValues<TEnum>();
        var choices = ImmutableArray.CreateBuilder<FieldChoice>(values.Length);
        foreach (var v in values) {
            var id = type.Codec.Encode(v)?.GetValue<string>() ?? v.ToString();
            choices.Add(new FieldChoice(id, labelOf(v)));
        }
        return type with { Hints = type.Hints with { Choice = new ChoiceHints(choices.MoveToImmutable()) } };
    }
}
