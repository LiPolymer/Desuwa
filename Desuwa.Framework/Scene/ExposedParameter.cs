using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Scene;

public sealed record ParameterDescriptor(Guid Id, string Name, ParameterValue DefaultValue,
    string Unit = "", double DisplayScale = 1, double Min = 0, double Max = 0, bool Clamp = false) {
    public DriverValueKind? SignalKind => DefaultValue.TryGetSignal(out var signal) ? signal.Kind : null;
}

/// <summary>A parameter binding resolved against one document. Pure content model (no UI controls).</summary>
public sealed class ExposedParameter {
    readonly PluginRegistry _registry;
    readonly ModelField? _editorField;

    public ParameterDefinition Definition { get; }
    public ParameterSource Source { get; }
    public Guid Id => Definition.Id;
    public string Name => Definition.Name;
    public string Group => Definition.Group;
    public bool Drivable => Source.Drivable;
    public bool HasDrivers => Source.IsOwned ? Source.Model.Drivers.Count != 0 : Source.Operations.Exists(d => d.IsEnabled);
    public ParameterValue DefaultValue { get; }
    public ParameterDescriptor Descriptor { get; }
    public PropertyType? PropertyType => _editorField?.Type;
    internal ModelField? EditorField => _editorField;
    internal PluginRegistry Registry => _registry;

    internal ExposedParameter(ParameterDefinition definition, ParameterSource source, PluginRegistry registry) {
        Definition = definition;
        Source = source;
        _registry = registry;

        var name = Group.Length == 0 ? Name : $"{Group}/{Name}";
        if (source.Model is SceneVariable variable) {
            var scale = NormalizeDisplayScale(variable.DisplayScale);
            DefaultValue = ParameterValue.FromSignal(variable.Value);
            Descriptor = new(Id, name, DefaultValue, variable.Unit, scale,
                variable.Min, variable.Max, variable.Clamp);
            _editorField = BuildVariableField(variable, Name, scale);
        } else if (source.Field is { } field) {
            DefaultValue = ReadFieldAsParameter(field, source.Model);
            var num = field.Hints.Number;
            Descriptor = new(Id, name, DefaultValue, field.Slot?.Unit ?? num?.Unit ?? "",
                field.DisplayScale, field.Min, field.Max, num?.Clamp ?? true);
            _editorField = field;
        } else {
            DefaultValue = SnapshotOwned((OwnedModel)source.Model);
            Descriptor = new(Id, name, DefaultValue);
        }
    }

    ParameterValue ReadFieldAsParameter(ModelField field, IDrivable model) =>
        field.Type.SupportsSignal
            ? ParameterValue.FromSignal(field.ReadSignal(model))
            : SnapshotField(field, field.EncodeValue(model));

    ParameterValue SnapshotField(ModelField field, JsonNode? value) {
        if (value is JsonObject data && field.Hints.File is { } file &&
            _registry.FileAssets.FirstOrDefault(kind => kind.Type == file.SlotType) is { } kind)
            data["$slot"] = kind.Id;
        return ParameterValue.FromJson(value);
    }

    static double NormalizeDisplayScale(double scale) =>
        double.IsFinite(scale) && scale > 0 ? scale : 1;

    ModelField? BuildVariableField(SceneVariable variable, string label, double scale) {
        double min = variable.Clamp ? variable.Min : -DriverMath.MaxAmount;
        double max = variable.Clamp ? variable.Max : DriverMath.MaxAmount;
        double step = 0.1 / scale;
        return variable.Kind switch {
            DriverValueKind.Number => new ModelField<double>("value", label,
                Properties.Number.WithRange(min, max, variable.Clamp).WithStep(step).WithDisplayScale(scale).WithUnit(variable.Unit),
                variable.Value.AsNumber()),
            DriverValueKind.Vector2 => new ModelField<Avalonia.Vector>("value", label,
                Properties.Vector2.WithRange(min, max, variable.Clamp).WithStep(step).WithDisplayScale(scale).WithUnit(variable.Unit),
                variable.Value.AsVector()),
            DriverValueKind.Bool => new ModelField<bool>("value", label, Properties.Boolean, variable.Value.AsBool()),
            DriverValueKind.Color => new ModelField<Avalonia.Media.Color>("value", label, Properties.Color, variable.Value.AsColor()),
            DriverValueKind.Resource => variable.Value.Constraint is { } type && _registry.FindConstraint(type.Id) is { } constraint
                ? new ModelField<ResourceReference?>("value", label, Properties.Resource(constraint), variable.Value.AsResource()) : null,
            _ => new ModelField<string>("value", label, Properties.Text, variable.Value.AsString())
        };
    }

    internal ParameterValue SnapshotOwned(OwnedModel model) =>
        ParameterValue.FromJson(new DriverStateContext(_registry).WriteChild(model.Owner!, model));

    internal OwnedModel CloneOwnedFrom(ParameterValue value) =>
        new DriverStateContext(_registry).ReadChild<OwnedModel>(value.ReadJsonObject());

    internal void ApplyOwnedFrom(ParameterValue value, OwnedModel target) =>
        new DriverStateContext(_registry).ReadChild(value.ReadJsonObject(), target);

    public bool Accepts(ParameterValue value) {
        if (value.Kind != DefaultValue.Kind) return false;
        if (Source.Model is SceneVariable variable)
            return value.TryGetSignal(out var sig) && sig.SameType(variable.Value) &&
                (sig.Constraint == null || _editorField?.AcceptsSignal(sig) == true);
        if (Source.Field is { } field) {
            if (field.Type.SupportsSignal)
                return value.TryGetSignal(out var sig) && field.AcceptsSignal(sig);
            if (!value.IsProperty) return false;
            try {
                var decoded = field.Type.DecodeBoxed(value.ReadJson());
                return field.AcceptsObject(decoded);
            } catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or FormatException) {
                return false;
            }
        }
        if (value == DefaultValue) return true;
        if (!value.IsProperty) return false;
        try {
            var data = value.ReadJsonObject();
            if (data["type"]?.GetValue<string>() != Source.Owned!.Id) return false;
            new DriverStateContext(_registry).ReadChild<OwnedModel>(data);
            return true;
        } catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException or FormatException) {
            return false;
        }
    }

    /// <summary>Converts a <see cref="ParameterValue"/> into its typed CLR value for field/variable parameters.</summary>
    public object? DecodeToObject(ParameterValue value) {
        if (_editorField == null)
            throw new InvalidOperationException("Owned model parameters do not map to a single field object.");
        if (_editorField.Type.SupportsSignal && value.TryGetSignal(out var sig))
            return _editorField.Type.FromSignalBoxed(sig);
        return _editorField.Type.DecodeBoxed(value.ReadJson());
    }

    /// <summary>Converts a typed CLR value into a <see cref="ParameterValue"/> for field/variable parameters.</summary>
    public ParameterValue EncodeFromObject(object? value) {
        if (_editorField == null)
            throw new InvalidOperationException("Owned model parameters do not map to a single field object.");
        if (_editorField.Type.SupportsSignal)
            return ParameterValue.FromSignal(_editorField.Type.ToSignalBoxed(value));
        return SnapshotField(_editorField, _editorField.Type.EncodeBoxed(value));
    }

    /// <summary>Creates a UI-independent <see cref="IPropertyBinding"/> over an override store for field/variable parameters.</summary>
    public IPropertyBinding CreateOverrideBinding(
        Func<(bool HasOverride, ParameterValue Value)> read,
        Action<ParameterValue> write,
        Action clear,
        Action<Action>? subscribe = null,
        Action<Action>? unsubscribe = null,
        IPropertyEditSession? editSession = null,
        bool isReadOnly = false) {
        if (_editorField == null)
            throw new InvalidOperationException(Source.IsOwned
                ? "Use OwnedModel editor for composite owned parameters."
                : "Parameter editor is unavailable because its resource constraint is not registered.");
        var defaultObj = DecodeToObject(DefaultValue);
        return _editorField.CreateOverrideBinding(
            defaultObj,
            () => {
                var (has, val) = read();
                if (!has || !Accepts(val)) return (false, defaultObj);
                return (true, DecodeToObject(val));
            },
            obj => write(EncodeFromObject(obj)),
            clear,
            subscribe,
            unsubscribe,
            editSession,
            isReadOnly);
    }

    /// <summary>Creates a UI-independent <see cref="IPropertyBinding"/> for ephemeral preview editing.</summary>
    public IPropertyBinding CreatePreviewBinding(ParameterValue initial, Action<ParameterValue>? onChanged = null, bool isReadOnly = false) {
        if (_editorField == null)
            throw new InvalidOperationException(Source.IsOwned
                ? "Use OwnedModel editor for composite owned parameters."
                : "Parameter editor is unavailable because its resource constraint is not registered.");
        var initObj = Accepts(initial) ? DecodeToObject(initial) : DecodeToObject(DefaultValue);
        return _editorField.CreatePreviewBinding(
            initObj,
            onChanged == null ? null : obj => onChanged(EncodeFromObject(obj)),
            isReadOnly);
    }

    /// <summary>Write the author source, not an instance override. Resolve again to read a new defaults snapshot.</summary>
    public void SetDefault(ParameterValue value) {
        if (!Accepts(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (Source.Model is SceneVariable { Clamp: true } variable && value.TryGetSignal(out var sig) &&
            sig.Kind is DriverValueKind.Number or DriverValueKind.Vector2)
            value = ParameterValue.FromSignal(sig.Clamp(variable.Min, variable.Max));
        Apply(value);
    }

    internal void Apply(ParameterValue value) {
        if (Source.Field is { } field) {
            if (field.Type.SupportsSignal && value.TryGetSignal(out var sig))
                field.WriteSignal(Source.Model, sig);
            else
                field.DecodeValue(Source.Model, value.ReadJson());
        } else if (Source.Model is OwnedModel owned) {
            ApplyOwnedFrom(value, owned);
        } else {
            ((SceneVariable)Source.Model).Value = value.Signal;
        }
    }
}
