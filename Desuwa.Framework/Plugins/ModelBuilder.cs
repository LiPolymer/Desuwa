using System.Text.Json.Nodes;
using Avalonia.Controls;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Ponder;

namespace Desuwa.Framework.Plugins;

internal static class ModelBuilder {
    internal static void RegisterBoundField(ModelRegistration entry, ModelField bound) {
        bound.Validate();
        entry.AddField(bound);
        if (bound.Drivable)
            entry.AddDriverSlot(bound.CreateBoundDriverSlot());
    }
}

public abstract partial class ModelBuilder<T, TBuilder> where T : class where TBuilder : ModelBuilder<T, TBuilder> {
    private protected readonly ModelRegistration Entry;

    private protected ModelBuilder(ModelRegistration entry) {
        Entry = entry;
        GeneratedModelSchemas.Apply(typeof(T), entry);
    }

    /// <summary>Describe how to configure this model using its serialized field names.</summary>
    public TBuilder AuthoringHelp(string text) {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (Entry.Published || Entry.AuthoringHelp != null)
            throw new InvalidOperationException($"Cannot redefine authoring help for '{Entry.Id}'.");
        Entry.AuthoringHelp = text.Trim();
        return (TBuilder)this;
    }

    /// <summary>
    /// Registers a pre-bound <see cref="ModelField{TValue}"/> (created via <see cref="ModelField.Bind{TModel, TValue}"/>).
    /// </summary>
    public TBuilder Field<TValue>(
        ModelField<TValue> field,
        Func<T, bool>? visible = null,
        Func<T, bool>? active = null,
        Func<T, bool>? persist = null,
        Func<T, bool>? when = null) {
        ArgumentNullException.ThrowIfNull(field);
        if (!field.IsBound || !field.IsWritable)
            throw new ArgumentException($"Field '{field.Id}' is not pre-bound; supply getter and setter delegates.", nameof(field));
        if (when != null) {
            if (visible != null || active != null || persist != null)
                throw new ArgumentException($"Cannot combine 'when' with explicit predicates on field '{field.Id}'.");
            visible = active = persist = when;
        }
        if (visible != null && field.Visible != null ||
            active != null && field.Active != null ||
            persist != null && field.Persist != null)
            throw new ArgumentException($"Duplicate predicate for field '{field.Id}'.");

        var bound = visible == null && active == null && persist == null
            ? field
            : field with {
                Visible = visible == null ? field.Visible : model => visible((T)model),
                Active = active == null ? field.Active : model => active((T)model),
                Persist = persist == null ? field.Persist : model => persist((T)model)
            };
        ModelBuilder.RegisterBoundField(Entry, bound);
        return (TBuilder)this;
    }

    /// <summary>
    /// Registers a declared <see cref="ModelField{TValue}"/> on this model.
    /// <paramref name="when"/> is a shorthand that sets <paramref name="visible"/>, <paramref name="active"/>,
    /// and <paramref name="persist"/> together for discriminated models.
    /// </summary>
    public TBuilder Field<TValue>(
        ModelField<TValue> field,
        Func<T, TValue> get,
        Action<T, TValue> set,
        Func<T, bool>? visible = null,
        Func<T, bool>? active = null,
        Func<T, bool>? persist = null,
        Func<T, bool>? when = null) {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        if (when != null) {
            if (visible != null || active != null || persist != null)
                throw new ArgumentException($"Cannot combine 'when' with explicit predicates on field '{field.Id}'.");
            visible = active = persist = when;
        }
        if (visible != null && field.Visible != null ||
            active != null && field.Active != null ||
            persist != null && field.Persist != null)
            throw new ArgumentException($"Duplicate predicate for field '{field.Id}'.");

        var bound = field with {
            TypedGetter = model => get((T)model),
            TypedSetter = (model, value) => set((T)model, value),
            Visible = visible == null ? field.Visible : model => visible((T)model),
            Active = active == null ? field.Active : model => active((T)model),
            Persist = persist == null ? field.Persist : model => persist((T)model)
        };
        ModelBuilder.RegisterBoundField(Entry, bound);
        return (TBuilder)this;
    }

    /// <summary>Inline field declaration built directly on a <see cref="PropertyType{TValue}"/>.</summary>
    public TBuilder Field<TValue>(
        string id,
        string label,
        PropertyType<TValue> type,
        TValue defaultValue,
        Func<T, TValue> get,
        Action<T, TValue> set,
        bool drivable = false,
        bool transient = false,
        bool showInInspector = true,
        bool exposable = true,
        Func<T, bool>? visible = null,
        Func<T, bool>? active = null,
        Func<T, bool>? persist = null,
        Func<T, bool>? when = null,
        Func<T, bool>? useSlotUnits = null,
        DriverSlot? slot = null) =>
        Field(new ModelField<TValue>(id, label, type, defaultValue,
            drivable: drivable, transient: transient, showInInspector: showInInspector, exposable: exposable,
            useSlotUnits: useSlotUnits == null ? null : model => useSlotUnits((T)model), slot: slot),
            get, set, visible: visible, active: active, persist: persist, when: when);

    /// <summary>Attaches a custom Avalonia property editor to a registered field, keeping the model class UI-free.</summary>
    public TBuilder Editor<TValue>(ModelField<TValue> field, PropertyEditorFactory<TValue> factory) {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(factory);
        var key = new PropertyEditorKey<TValue>();
        EditorRegistry.Register(key, factory);
        Entry.SetFieldEditor(field.Id, key);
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

    /// <summary>
    /// Registers a declarative <see cref="InspectorForm{T}"/> for this model.
    /// Automatically registers BOTH single-target AND multi-target inspectors when multi-capable items are present.
    /// </summary>
    public TBuilder Inspector(string? title, Action<InspectorForm<T>> layout) {
        ArgumentNullException.ThrowIfNull(layout);
        var form = new InspectorForm<T>();
        layout(form);
        var entry = Entry;
        entry.InspectorTitle ??= title;
        InspectorRegistry.Register(entry, new InspectorRegistration(title, (targets, context) => {
            var model = (T)targets.Single();
            return form.CreateSingle(model, context, model is Driver driver ? driver.GetFields() : entry.GetFields());
        }), multi: false);

        if (entry is not DriverRegistration && form.CanRenderMulti) {
            InspectorRegistry.Register(entry, new InspectorRegistration(title, (targets, context) => {
                var typed = new T[targets.Count];
                for (int i = 0; i < targets.Count; i++) typed[i] = (T)targets[i];
                return form.CreateMulti(Array.AsReadOnly(typed), context, entry.GetFields());
            }), multi: true, isAutoMulti: true);
        }
        return (TBuilder)this;
    }

    public TBuilder Inspector<TControl>(string? title = null) where TControl : Control, new() {
        Entry.InspectorTitle ??= title;
        InspectorRegistry.Register(Entry, new InspectorRegistration(title, static (targets, context) => {
            if (targets.Count != 1)
                throw new InvalidOperationException("A single inspector requires one target.");
            return InspectorMount.Create<T, TControl>((T)targets[0], context);
        }), multi: false);
        return (TBuilder)this;
    }

    /// <summary>Registers an interactive ponder storyboard attached to this model.</summary>
    public TBuilder Ponder(string title, Action<PonderBuilder> build) =>
        Ponder($"ponder-{Entry.Ponders.Count}", title, build);

    /// <summary>Registers an interactive ponder storyboard with an explicit stable id.</summary>
    public TBuilder Ponder(string id, string title, Action<PonderBuilder> build) {
        Entry.AddPonder(new PonderDefinition(id, title, build));
        return (TBuilder)this;
    }
}

public abstract class InspectableModelBuilder<T, TBuilder> : ModelBuilder<T, TBuilder>
    where T : class where TBuilder : InspectableModelBuilder<T, TBuilder> {
    private protected InspectableModelBuilder(ModelRegistration entry) : base(entry) { }

    public TBuilder MultiInspector<TControl>(string? title = null) where TControl : Control, new() {
        InspectorRegistry.Register(Entry, new InspectorRegistration(title, static (targets, context) => {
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
