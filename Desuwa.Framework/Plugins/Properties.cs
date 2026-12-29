using System.Collections.Immutable;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;

namespace Desuwa.Framework.Plugins;

/// <summary>Built-in composable <see cref="PropertyType{T}"/> descriptors.</summary>
public static class Properties {
    static readonly PropertyCodec<double> DoubleCodec = new(
        static v => JsonValue.Create(v),
        static node => node is JsonValue jv && jv.TryGetValue<double>(out var d) && double.IsFinite(d)
            ? d : throw new JsonException("Expected finite number."));

    static readonly PropertyCodec<int> IntCodec = new(
        static v => JsonValue.Create(v),
        static node => node is JsonValue jv && jv.TryGetValue<int>(out var i)
            ? i : throw new JsonException("Expected integer."));

    static readonly PropertyCodec<bool> BoolCodec = new(
        static v => JsonValue.Create(v),
        static node => node is JsonValue jv && jv.TryGetValue<bool>(out var b)
            ? b : throw new JsonException("Expected boolean."));

    static readonly PropertyCodec<string> StringCodec = new(
        static v => JsonValue.Create(v ?? string.Empty),
        static node => node is JsonValue jv && jv.TryGetValue<string>(out var s)
            ? s : throw new JsonException("Expected string."));

    static readonly PropertyCodec<Color> ColorCodec = new(
        static c => JsonValue.Create(DriverValue.FormatColor(c)),
        static node => node is JsonValue jv && jv.TryGetValue<string>(out var s) && Avalonia.Media.Color.TryParse(s, out var c)
            ? c : throw new JsonException("Expected color string."));

    static readonly PropertyCodec<Vector> VectorCodec = new(
        static v => new JsonObject { ["x"] = v.X, ["y"] = v.Y },
        static node => {
            if (node is not JsonObject obj ||
                obj["x"] is not JsonValue jx || !jx.TryGetValue<double>(out var x) || !double.IsFinite(x) ||
                obj["y"] is not JsonValue jy || !jy.TryGetValue<double>(out var y) || !double.IsFinite(y))
                throw new JsonException("Expected vector object { x, y }.");
            return new Vector(x, y);
        });

    static readonly PropertyCodec<Point> PointCodec = new(
        static p => new JsonObject { ["x"] = p.X, ["y"] = p.Y },
        static node => {
            if (node is not JsonObject obj ||
                obj["x"] is not JsonValue jx || !jx.TryGetValue<double>(out var x) || !double.IsFinite(x) ||
                obj["y"] is not JsonValue jy || !jy.TryGetValue<double>(out var y) || !double.IsFinite(y))
                throw new JsonException("Expected point object { x, y }.");
            return new Point(x, y);
        });

    static readonly SignalAdapter<double> DoubleSignal = new(
        DriverValueKind.Number,
        static v => DriverValue.FromNumber(v),
        static v => v.AsNumber());

    static readonly SignalAdapter<int> IntSignal = new(
        DriverValueKind.Number,
        static v => DriverValue.FromNumber(v),
        static v => (int)Math.Round(v.AsNumber()));

    static readonly SignalAdapter<bool> BoolSignal = new(
        DriverValueKind.Bool,
        static v => DriverValue.FromBool(v),
        static v => v.AsBool());

    static readonly SignalAdapter<string> StringSignal = new(
        DriverValueKind.String,
        static v => DriverValue.FromString(v),
        static v => v.AsString());

    static readonly SignalAdapter<Color> ColorSignal = new(
        DriverValueKind.Color,
        static v => DriverValue.FromColor(v),
        static v => v.AsColor());

    static readonly SignalAdapter<Vector> VectorSignal = new(
        DriverValueKind.Vector2,
        static v => DriverValue.FromVector(v),
        static v => v.AsVector());

    static readonly SignalAdapter<Point> PointSignal = new(
        DriverValueKind.Vector2,
        static p => DriverValue.FromVector(new Vector(p.X, p.Y)),
        static v => {
            var vec = v.AsVector();
            return new Point(vec.X, vec.Y);
        });

    public static PropertyType<double> Number { get; } = new(
        DoubleCodec,
        new PropertyHints(Number: new NumberHints(
            Min: -DriverMath.MaxAmount, Max: DriverMath.MaxAmount, Step: 0.1, Format: "0.###")),
        validator: static v => DriverMath.IsFiniteInRange(v, -DriverMath.MaxAmount, DriverMath.MaxAmount),
        coerce: static v => double.IsFinite(v) ? Math.Clamp(v, -DriverMath.MaxAmount, DriverMath.MaxAmount) : 0,
        signal: DoubleSignal);

    public static PropertyType<int> Integer { get; } = new(
        IntCodec,
        new PropertyHints(Number: new NumberHints(
            Min: -DriverMath.MaxAmount, Max: DriverMath.MaxAmount, Step: 1, DragStep: 1, Format: "0", IsInteger: true)),
        validator: static v => v is >= -100_000 and <= 100_000,
        coerce: static v => Math.Clamp(v, -100_000, 100_000),
        signal: IntSignal);

    public static PropertyType<double> Ratio { get; } =
        Number.WithRange(0, 1).WithStep(0.01, largeStep: 0.1, dragStep: 0.01).WithDisplayScale(100).WithUnit("%").WithFormat("0.#");

    public static PropertyType<double> Length { get; } =
        Number.WithRange(0, 4096).WithStep(1, largeStep: 10, dragStep: 1).WithUnit("px").WithFormat("0.##");

    public static PropertyType<double> Angle { get; } =
        Number.WithRange(-360, 360, clamp: false).WithStep(1, largeStep: 15, dragStep: 1).WithUnit("°").WithFormat("0.##");

    public static PropertyType<double> Duration { get; } =
        Number.WithRange(0, 600).WithStep(0.1, largeStep: 1, dragStep: 0.1).WithUnit("s").WithFormat("0.##");

    public static PropertyType<bool> Boolean { get; } = new(
        BoolCodec,
        signal: BoolSignal);

    public static PropertyType<string> Text { get; } = new(
        StringCodec,
        new PropertyHints(Text: new TextHints()),
        validator: static v => v != null,
        coerce: static v => v ?? string.Empty,
        comparer: StringComparer.Ordinal,
        signal: StringSignal);

    /// <summary>String signal with scene-variable references and optional consumer-specific completions.</summary>
    public static PropertyType<string> TemplateText(params ImmutableArray<TemplateSuggestion> suggestions) =>
        Text with {
            Hints = new PropertyHints(Text: new TextHints { Suggestions = suggestions }),
            References = Plugins.TemplateText.References
        };

    /// <summary>String signal with scene-variable references and one or more reusable token dialects.</summary>
    public static PropertyType<string> TemplateText(params ImmutableArray<TemplateDialect> dialects) =>
        Text with {
            Hints = new PropertyHints(Text: new TextHints { Dialects = dialects }),
            References = Plugins.TemplateText.References
        };

    public static PropertyType<Color> Color { get; } = new(
        ColorCodec,
        signal: ColorSignal);

    public static PropertyType<Vector> Vector2 { get; } = new(
        VectorCodec,
        new PropertyHints(Number: new NumberHints(
            Min: -DriverMath.MaxAmount, Max: DriverMath.MaxAmount, Step: 1, Format: "0.##")),
        validator: static v => DriverMath.IsFiniteInRange(v.X, -DriverMath.MaxAmount, DriverMath.MaxAmount) &&
                               DriverMath.IsFiniteInRange(v.Y, -DriverMath.MaxAmount, DriverMath.MaxAmount),
        coerce: static v => new Vector(
            double.IsFinite(v.X) ? Math.Clamp(v.X, -DriverMath.MaxAmount, DriverMath.MaxAmount) : 0,
            double.IsFinite(v.Y) ? Math.Clamp(v.Y, -DriverMath.MaxAmount, DriverMath.MaxAmount) : 0),
        signal: VectorSignal);

    public static PropertyType<Vector> RelativePoint { get; } =
        Vector2.WithRange(-10, 10).WithStep(0.01, largeStep: 0.1, dragStep: 0.01).WithDisplayScale(100).WithUnit("%").WithFormat("0.#");

    public static PropertyType<Point> Point { get; } = new(
        PointCodec,
        new PropertyHints(Number: new NumberHints(
            Min: -DriverMath.MaxAmount, Max: DriverMath.MaxAmount, Step: 1, Format: "0.##")),
        validator: static p => DriverMath.IsFiniteInRange(p.X, -DriverMath.MaxAmount, DriverMath.MaxAmount) &&
                               DriverMath.IsFiniteInRange(p.Y, -DriverMath.MaxAmount, DriverMath.MaxAmount),
        coerce: static p => new Point(
            double.IsFinite(p.X) ? Math.Clamp(p.X, -DriverMath.MaxAmount, DriverMath.MaxAmount) : 0,
            double.IsFinite(p.Y) ? Math.Clamp(p.Y, -DriverMath.MaxAmount, DriverMath.MaxAmount) : 0),
        signal: PointSignal);

    /// <summary>
    /// Creates an enum property type serialized as camelCase strings by default, with optional
    /// custom name mapping and display labels.
    /// </summary>
    public static PropertyType<TEnum> Enum<TEnum>(
        Func<TEnum, string>? labelOf = null,
        Func<TEnum, string>? nameOf = null) where TEnum : struct, Enum {
        var values = System.Enum.GetValues<TEnum>();
        var toName = new Dictionary<TEnum, string>(values.Length);
        var fromName = new Dictionary<string, TEnum>(values.Length, StringComparer.Ordinal);
        var choices = ImmutableArray.CreateBuilder<FieldChoice>(values.Length);
        foreach (var v in values) {
            var memberName = System.Enum.GetName(v) ?? v.ToString();
            var raw = nameOf != null ? nameOf(v) : ToCamelCase(memberName);
            toName[v] = raw;
            fromName[raw] = v;
            string label;
            if (labelOf != null) {
                label = labelOf(v);
            } else {
                var field = typeof(TEnum).GetField(memberName, BindingFlags.Public | BindingFlags.Static);
                label = field?.GetCustomAttribute<DisplayAttribute>()?.GetName()
                    ?? field?.GetCustomAttribute<DescriptionAttribute>()?.Description
                    ?? memberName;
            }
            choices.Add(new FieldChoice(raw, label));
        }

        return new PropertyType<TEnum>(
            new PropertyCodec<TEnum>(
                v => toName.TryGetValue(v, out var name)
                    ? JsonValue.Create(name)
                    : throw new JsonException($"Invalid enum value '{v}' for '{typeof(TEnum).Name}'."),
                node => node is JsonValue jv && jv.TryGetValue<string>(out var name) && fromName.TryGetValue(name, out var parsed)
                    ? parsed : throw new JsonException($"Invalid enum value for '{typeof(TEnum).Name}'.")),
            new PropertyHints(Choice: new ChoiceHints(choices.MoveToImmutable())),
            validator: v => toName.ContainsKey(v));
    }

    public static PropertyType<TEnum> Enum<TEnum>(params (TEnum Value, string Label)[] labels) where TEnum : struct, Enum {
        var map = labels.ToDictionary(pair => pair.Value, pair => pair.Label);
        return Enum<TEnum>(labelOf: v => map.TryGetValue(v, out var label) ? label : v.ToString());
    }

    /// <summary>Wraps a reference-type <see cref="PropertyType{T}"/> so <see langword="null"/> is valid and serialized as JSON null.</summary>
    public static PropertyType<T?> Optional<T>(PropertyType<T> inner, T? enabledDefault = null) where T : class {
        ArgumentNullException.ThrowIfNull(inner);
        return new PropertyType<T?>(
            new PropertyCodec<T?>(
                v => v is null ? null : inner.Encode(v),
                node => node is null ? null : inner.Decode(node)),
            new PropertyHints(IsOptional: true, InnerType: inner, EnabledDefault: enabledDefault),
            validator: v => v is null || inner.IsValid(v),
            coerce: v => v is null ? null : inner.Normalize(v),
            comparer: EqualityComparer<T?>.Create(
                (a, b) => a is null ? b is null : b is not null && inner.ValuesEqual(a, b),
                v => v is null ? 0 : inner.Comparer.GetHashCode(v)),
            references: inner.References == null ? null : new ReferenceAdapter<T?>(
                (v, visit) => { if (v is not null) inner.References.Collect(v, visit); },
                inner.References.RemapIds == null ? null : (v, remap) => v is null ? null : inner.References.RemapIds(v, remap),
                inner.References.RemapFiles == null ? null : (v, remap) => v is null ? null : inner.References.RemapFiles(v, remap)));
    }

    /// <summary>Wraps a value-type <see cref="PropertyType{T}"/> so <see langword="null"/> is valid and serialized as JSON null.</summary>
    public static PropertyType<T?> OptionalStruct<T>(PropertyType<T> inner, T? enabledDefault = null) where T : struct {
        ArgumentNullException.ThrowIfNull(inner);
        object? defaultEnabled = enabledDefault.HasValue
            ? enabledDefault.Value
            : typeof(T) == typeof(bool) ? true : null;
        return new PropertyType<T?>(
            new PropertyCodec<T?>(
                v => v.HasValue ? inner.Encode(v.Value) : null,
                node => node is null ? null : inner.Decode(node)),
            new PropertyHints(IsOptional: true, InnerType: inner, EnabledDefault: defaultEnabled),
            validator: v => !v.HasValue || inner.IsValid(v.Value),
            coerce: v => v.HasValue ? inner.Normalize(v.Value) : null,
            comparer: EqualityComparer<T?>.Create(
                (a, b) => !a.HasValue ? !b.HasValue : b.HasValue && inner.ValuesEqual(a.Value, b.Value),
                v => v.HasValue ? inner.Comparer.GetHashCode(v.Value) : 0),
            references: inner.References == null ? null : new ReferenceAdapter<T?>(
                (v, visit) => { if (v.HasValue) inner.References.Collect(v.Value, visit); },
                inner.References.RemapIds == null ? null : (v, remap) => v.HasValue ? inner.References.RemapIds(v.Value, remap) : null,
                inner.References.RemapFiles == null ? null : (v, remap) => v.HasValue ? inner.References.RemapFiles(v.Value, remap) : null));
    }

    /// <summary>File reference property type with clean tag encoding, <see cref="FileHints"/>, and reference discovery/remapping.</summary>
    public static PropertyType<FileReference?> File(FileSlotType slotType) {
        ArgumentNullException.ThrowIfNull(slotType);
        return new PropertyType<FileReference?>(
            new PropertyCodec<FileReference?>(FileReference.Encode, FileReference.Decode),
            new PropertyHints(File: new FileHints(slotType)),
            references: new ReferenceAdapter<FileReference?>(
                Collect: (file, visit) => {
                    if (file == null) return;
                    visit(new ContentReference(
                        ReferenceKind.File,
                        AssetId: file is FileReference.Managed managed ? managed.AssetId : null,
                        File: file,
                        FileSlotType: slotType,
                        SlotName: slotType.Name));
                },
                RemapIds: static (file, remap) => file is FileReference.Managed managed && remap(managed.AssetId.Value) is { } next
                    ? new FileReference.Managed(new AssetId(next), managed.Extension)
                    : file,
                RemapFiles: static (file, remap) => file == null ? null : remap(file)));
    }

    public static PropertyType<ResourceCollection?> Collection(ResourceConstraint constraint) => new(
        new(value => value?.Encode(constraint), node => node == null ? null : ResourceCollection.Decode(node, constraint)),
        new PropertyHints(Collection: constraint),
        signal: new(DriverValueKind.Resource, value => DriverValue.FromResource(ResourceConstraint.CollectionOf(constraint), value),
            value => (ResourceCollection?)value.AsResource(),
            (id, label, _) => DriverSlot.Resource(id, label, ResourceConstraint.CollectionOf(constraint))),
        references: new(Collect: (value, visit) => {
            if (value is ResourceCollection.Snapshot snapshot)
                foreach (var item in snapshot.Items)
                    visit(new(ReferenceKind.File, File: item, AssetId: (item as FileReference.Managed)?.AssetId, FileSlotType: constraint.Files));
            if (value is ResourceCollection.Folder folder)
                visit(new(ReferenceKind.File, File: new FileReference.External(folder.Path), FileSlotType: constraint.FolderSlot));
        }, RemapIds: static (value, map) => value?.Remap(item => item is FileReference.Managed file && map(file.AssetId.Value) is { } id
            ? new FileReference.Managed(new AssetId(id), file.Extension) : item),
            RemapFiles: static (value, map) => value?.Remap(map)));

    public static PropertyType<ResourceReference?> Resource(ResourceConstraint type) {
        var file = File(type.Files);
        var collection = type.CollectionMember is { } member ? Collection(member) : null;
        return new(new(value => ResourceReference.EncodePersistent(value, type),
                node => collection != null && node is JsonObject obj && obj.ContainsKey("$collection")
                    ? collection.Decode(node) : FileReference.Decode(node)),
            type.Member != null ? collection!.Hints : file.Hints,
            validator: type.MayAccept,
            signal: new(DriverValueKind.Resource, value => DriverValue.FromResource(type, value),
                value => value.AsResource(), (id, label, _) => DriverSlot.Resource(id, label, type)),
            references: new((value, visit) => {
                if (value is ResourceCollection list) collection!.References!.Collect(list, visit);
                else file.References!.Collect(value as FileReference, visit);
            }, (value, remap) => value switch {
                ResourceCollection list => collection!.References!.RemapIds!(list, remap),
                FileReference item => file.References!.RemapIds!(item, remap),
                _ => value
            }, (value, remap) => value switch {
                ResourceCollection list => list.Remap(remap),
                FileReference item => remap(item),
                _ => value
            }));
    }

    public static PropertyType<AssetId?> Asset(string slotName = "asset") {
        ArgumentException.ThrowIfNullOrWhiteSpace(slotName);
        return new PropertyType<AssetId?>(
            new PropertyCodec<AssetId?>(
                static id => id?.Write(),
                static node => AssetId.Read(node)),
            references: new ReferenceAdapter<AssetId?>(
                Collect: (id, visit) => {
                    if (id is { } assetId)
                        visit(new ContentReference(ReferenceKind.Asset, TargetId: assetId.Value, AssetId: assetId, SlotName: slotName));
                },
                RemapIds: static (id, remap) => id is { } assetId && remap(assetId.Value) is { } next
                    ? new AssetId(next)
                    : id));
    }

    public static PropertyType<Guid> PrefabRef { get; } = new(
        new PropertyCodec<Guid>(
            static id => id == Guid.Empty ? null : JsonValue.Create(id.ToString("D")),
            static node => node == null ? Guid.Empty
                : node is JsonValue jv && jv.TryGetValue<string>(out var s) && Guid.TryParse(s, out var g) ? g
                : throw new JsonException("Invalid prefab ID.")),
        references: new ReferenceAdapter<Guid>(
            Collect: static (id, visit) => {
                if (id != Guid.Empty)
                    visit(new ContentReference(ReferenceKind.Prefab, TargetId: id));
            },
            RemapIds: static (id, remap) => id != Guid.Empty && remap(id) is { } next ? next : id));

    public static PropertyType<Guid> VariableRef { get; } = new(
        new PropertyCodec<Guid>(
            static id => id == Guid.Empty ? null : JsonValue.Create(id.ToString("D")),
            static node => node == null ? Guid.Empty
                : node is JsonValue jv && jv.TryGetValue<string>(out var s) && Guid.TryParse(s, out var g) ? g
                : throw new JsonException("Invalid variable ID.")),
        references: new ReferenceAdapter<Guid>(
            Collect: static (id, visit) => {
                if (id != Guid.Empty)
                    visit(new ContentReference(ReferenceKind.Variable, TargetId: id));
            },
            RemapIds: static (id, remap) => id != Guid.Empty && remap(id) is { } next ? next : id));

    public static PropertyType<T> Custom<T>(
        PropertyCodec<T> codec,
        PropertyHints? hints = null,
        Func<T, bool>? validator = null,
        Func<T, T>? coerce = null,
        IEqualityComparer<T>? comparer = null,
        SignalAdapter<T>? signal = null,
        ReferenceAdapter<T>? references = null) =>
        new(codec, hints, validator, coerce, comparer, signal, references);

    static string ToCamelCase(string name) {
        if (string.IsNullOrEmpty(name) || !char.IsUpper(name[0]))
            return name;
        if (name.Length == 1)
            return char.ToLowerInvariant(name[0]).ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }
}
