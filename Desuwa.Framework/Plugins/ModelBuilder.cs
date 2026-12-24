using System.Text.Json.Nodes;
using Avalonia.Controls;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;

namespace Desuwa.Framework.Plugins;

public abstract partial class ModelBuilder<T, TBuilder> where T : class where TBuilder : ModelBuilder<T, TBuilder> {
    private protected readonly ModelRegistration Entry;

    private protected ModelBuilder(ModelRegistration entry) => Entry = entry;

    public TBuilder FileSlot(FileSlotType type, Func<T, FileReference?> get, Action<T, FileReference?> set) {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        Entry.AddReference(new FileSlotBinding(type, model => get((T)model), (model, value) => set((T)model, value)));
        return (TBuilder)this;
    }

    public TBuilder AssetSlot(string name, Func<T, AssetId?> get) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(get);
        Entry.AddReference(new AssetSlotBinding(name, model => get((T)model)));
        return (TBuilder)this;
    }

    /// <summary>Fields persist by default. Visibility affects only editing; activation affects only evaluation.</summary>
    public TBuilder Field<TValue>(ModelField<TValue> field, Func<T, TValue> get, Action<T, TValue> set,
        Func<T, bool>? visible = null, Func<T, bool>? active = null) {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        if (visible != null && field.Visible != null || active != null && field.Active != null)
            throw new ArgumentException($"Duplicate predicate for field '{field.Id}'.");
        var bound = field with {
            Getter = model => field.Encode(get((T)model)),
            Setter = (model, value) => set((T)model, field.Decode(value)),
            Visible = visible == null ? field.Visible : model => visible((T)model),
            Active = active == null ? field.Active : model => active((T)model)
        };
        bound.Validate();
        Entry.AddField(bound);
        if (bound.Drivable) {
            var slot = bound.Slot ?? new DriverSlot(bound.Id, bound.Label, bound.Default.Kind,
                Min: bound.Min, Max: bound.Max, DisplayScale: bound.DisplayScale,
                SmallChange: bound.Step * bound.DisplayScale, DragStep: bound.Step * bound.DisplayScale);
            Entry.AddDriverSlot(slot with { ReadBase = bound.Getter, Active = bound.Active });
        }
        return (TBuilder)this;
    }

    /// <summary>Declare a derived binding without introducing a second editable or persisted property.</summary>
    public TBuilder Drive(DriverSlot slot) {
        ArgumentNullException.ThrowIfNull(slot);
        ModelField.ValidateKey(slot.Id);
        ArgumentNullException.ThrowIfNull(slot.ReadBase);
        Entry.AddDriverSlot(slot);
        return (TBuilder)this;
    }

    public TBuilder State(Action<T, JsonObject, DriverStateContext> write, Action<T, JsonObject, DriverStateContext> read) {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(read);
        Entry.AddState(write, read);
        return (TBuilder)this;
    }

    public TBuilder State(Action<T, JsonObject> write, Action<T, JsonObject> read) {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(read);
        Entry.AddState<T>((model, data, _) => write(model, data), (model, data, _) => read(model, data));
        return (TBuilder)this;
    }

    public TBuilder Inspector(string? title, Action<InspectorForm<T>> layout) {
        var form = new InspectorForm<T>();
        layout(form);
        var entry = Entry;
        entry.AddInspector(new InspectorRegistration(title, (targets, context) => {
            var model = (T)targets.Single();
            return form.Create(model, context, model is Driver driver ? driver.GetFields() : entry.GetFields());
        }), multi: false);
        return (TBuilder)this;
    }

    public TBuilder Inspector<TControl>(string? title = null) where TControl : Control, new() {
        Entry.AddInspector(new InspectorRegistration(title, static (targets, context) => {
            if (targets.Count != 1)
                throw new InvalidOperationException("A single inspector requires one target.");
            return InspectorMount.Create<T, TControl>((T)targets[0], context);
        }), multi: false);
        return (TBuilder)this;
    }
}

public abstract class InspectableModelBuilder<T, TBuilder> : ModelBuilder<T, TBuilder>
    where T : class where TBuilder : InspectableModelBuilder<T, TBuilder> {
    private protected InspectableModelBuilder(ModelRegistration entry) : base(entry) { }

    public TBuilder MultiInspector<TControl>(string? title = null) where TControl : Control, new() {
        Entry.AddInspector(new InspectorRegistration(title, static (targets, context) => {
            var typed = new T[targets.Count];
            for (int i = 0; i < targets.Count; i++) typed[i] = (T)targets[i];
            return InspectorMount.Create<IReadOnlyList<T>, TControl>(Array.AsReadOnly(typed), context);
        }), multi: true);
        return (TBuilder)this;
    }
}

public sealed class PlacementBuilder<T> : InspectableModelBuilder<T, PlacementBuilder<T>> where T : Placement {
    internal PlacementBuilder(PlacementRegistration entry) : base(entry) { }
}
