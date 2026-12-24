using System.Text.Json;
using Avalonia.Controls;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Scene;

/// <summary>A binding resolved against one document. Never share its accessors between instances.</summary>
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
    public DriverValue DefaultValue { get; }
    public SceneVariable Descriptor { get; }

    internal ExposedParameter(ParameterDefinition definition, ParameterSource source, PluginRegistry registry) {
        Definition = definition;
        Source = source;
        _registry = registry;
        var variable = source.Model as SceneVariable;
        var field = source.Field;
        DefaultValue = variable?.Value ?? field?.Read(source.Model) ?? Snapshot((OwnedModel)source.Model);
        Descriptor = new SceneVariable {
            Id = Id, Name = Group.Length == 0 ? Name : $"{Group}/{Name}", Kind = DefaultValue.Kind,
            Value = DefaultValue, IsExposed = true, Unit = variable?.Unit ?? field?.Slot?.Unit ?? "",
            Min = variable?.Min ?? field?.Min ?? 0, Max = variable?.Max ?? field?.Max ?? 0,
            Clamp = variable?.Clamp ?? field != null, DisplayScale = variable?.DisplayScale ?? field?.DisplayScale ?? 1
        };
        _editorField = field ?? (variable == null ? null : new ModelField("value", Name, DefaultValue,
            variable.Clamp ? variable.Min : -double.MaxValue, variable.Clamp ? variable.Max : double.MaxValue,
            step: .1 / variable.DisplayScale, DisplayScale: variable.DisplayScale));
    }

    DriverValue Snapshot(OwnedModel model) => DriverValue.Snapshot(new DriverStateContext(_registry).WriteChild(model.Owner!, model));

    public bool Accepts(DriverValue value) {
        if (value.Kind != DefaultValue.Kind || value.IsSnapshot != DefaultValue.IsSnapshot) return false;
        if (!Source.IsOwned) return Source.Field?.Accepts(value) ?? true;
        if (value == DefaultValue) return true;
        try {
            var data = value.ReadSnapshot();
            if (data["type"]?.GetValue<string>() != Source.Owned!.Id) return false;
            new DriverStateContext(_registry).ReadChild<OwnedModel>(data);
            return true;
        } catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException or FormatException) {
            return false;
        }
    }

    /// <summary>Write the author source, not an instance override. Resolve again to read a new defaults snapshot.</summary>
    public void SetDefault(DriverValue value) {
        if (!Accepts(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (Source.Model is SceneVariable { Clamp: true } variable && value.Kind is DriverValueKind.Number or DriverValueKind.Vector2)
            value = value.Clamp(variable.Min, variable.Max);
        Apply(value);
    }

    internal void Apply(DriverValue value) {
        if (Source.Field is { } field) field.Write(Source.Model, value);
        else if (Source.Model is OwnedModel owned)
            new DriverStateContext(_registry).ReadChild(value.ReadSnapshot(), owned);
        else ((SceneVariable)Source.Model).Value = value;
    }

    public (Control Editor, Action<DriverValue> Sync) CreateEditor(DriverValue initial, Action<DriverValue> commit,
        IServiceProvider? services, InspectorContext? context = null) {
        var current = initial;
        bool syncing = false;
        void Changed(DriverValue next) {
            if (syncing || next == current || !Accepts(next)) return;
            current = next;
            commit(next);
        }
        Control control;
        Action<DriverValue> refresh;
        if (_editorField is { } field) {
            control = FieldEditor.Create(field, initial, (value, _) => Changed(value), field.Slot, out refresh, services);
        } else {
            // Edit a detached copy, including stops and nested drivers. Only a committed change
            // creates an instance override; opening the editor never mutates the template.
            var model = new DriverStateContext(_registry).ReadChild<OwnedModel>(initial.ReadSnapshot());
            control = Source.Owned!.Editor!(model, ((OwnedModel)Source.Model).Owner!, services, context);
            void Publish() {
                if (!syncing) Changed(Snapshot(model));
            }
            model.PropertyChanged += (_, _) => Publish();
            model.ChildChanged += Publish;
            model.Drivers.Changed += Publish;
            refresh = value => new DriverStateContext(_registry).ReadChild(value.ReadSnapshot(), model);
        }
        return (new FieldHost(control), value => {
            if (value == current) return;
            syncing = true;
            try { refresh(current = value); }
            finally { syncing = false; }
        });
    }
}
