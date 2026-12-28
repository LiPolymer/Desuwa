using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Editing;

public sealed class InspectorRegistration {
    readonly Func<IReadOnlyList<object>, InspectorContext, InspectorMount> _mount;
    public string? Title { get; }

    internal InspectorRegistration(string? title, Func<IReadOnlyList<object>, InspectorContext, InspectorMount> mount) {
        Title = title;
        _mount = mount;
    }

    public InspectorMount Mount(IReadOnlyList<object> targets, InspectorContext context) => _mount(targets, context);
}

public static class InspectorRegistry {
    sealed class EntrySlots {
        internal InspectorRegistration? Single;
        internal InspectorRegistration? Multi;
        internal bool AutoMulti;
        internal InspectorRegistration? DefaultSingle;
        internal InspectorRegistration? DefaultMulti;
    }

    static readonly ConditionalWeakTable<ModelRegistration, EntrySlots> Slots = new();

    internal static void Register(ModelRegistration entry, InspectorRegistration inspector, bool multi, bool isAutoMulti = false) {
        if (entry.Published)
            throw new InvalidOperationException($"Cannot redefine the inspector for '{entry.Id}'.");
        var slots = Slots.GetOrCreateValue(entry);
        if (!multi) {
            if (slots.Single != null)
                throw new InvalidOperationException($"Cannot redefine the inspector for '{entry.Id}'.");
            slots.Single = inspector;
        } else {
            if (slots.Multi != null && !slots.AutoMulti)
                throw new InvalidOperationException($"Cannot redefine the multi inspector for '{entry.Id}'.");
            slots.Multi = inspector;
            slots.AutoMulti = isAutoMulti;
        }
    }

    public static InspectorRegistration? GetInspector(this ModelRegistration entry, bool multi) {
        ArgumentNullException.ThrowIfNull(entry);
        var slots = Slots.GetOrCreateValue(entry);
        if (!multi) {
            if (slots.Single != null) return slots.Single;
            if (!entry.HasAutoInspector) return null;
            return slots.DefaultSingle ??= new InspectorRegistration(entry.InspectorTitle, (targets, context) =>
                InspectorMount.CreateFields((IDrivable)targets.Single(), entry.GetFields(), context));
        }

        if (slots.Multi != null) return slots.Multi;
        if (slots.Single != null || !entry.HasAutoInspector) return null;
        return slots.DefaultMulti ??= new InspectorRegistration(entry.InspectorTitle, (targets, context) => {
            var models = new IDrivable[targets.Count];
            for (int i = 0; i < targets.Count; i++) models[i] = (IDrivable)targets[i];
            return InspectorMount.CreateMultiFields(models, entry.GetFields(), context);
        });
    }
}

public sealed class InspectorMount : IDisposable {
    Action? _unmount;
    public Control View { get; }

    internal InspectorMount(Control view, Action? unmount = null) {
        View = view;
        _unmount = unmount;
    }

    internal static InspectorMount CreateFields(IDrivable model, IReadOnlyList<ModelField> fields,
        InspectorContext context, bool explicitSelection = false) {
        var layout = new InspectorLayout();
        var bindings = new List<IDisposable>();
        var buildContext = new EditorBuildContext(context.Services, Inspector: context, Lifetime: context.Lifetime);
        foreach (var field in fields) {
            if (!explicitSelection && !field.ShowInInspector) continue;
            if (!field.IsWritable) continue;
            var binding = field.CreateModelBinding(model, context.EditSession);
            bindings.Add(binding);
            layout.Add(FieldHost.Bind(binding, buildContext with { Units = field.Slot }, null, false, model));
        }
        var panel = layout.Build(context, bindings);
        panel.DataContext = model;
        return new InspectorMount(panel, () => {
            foreach (var b in bindings) b.Dispose();
        });
    }

    internal static InspectorMount CreateMultiFields(IReadOnlyList<IDrivable> targets, IReadOnlyList<ModelField> fields,
        InspectorContext context, bool explicitSelection = false) {
        var layout = new InspectorLayout();
        var bindings = new List<IDisposable>();
        var buildContext = new EditorBuildContext(context.Services, Inspector: context, Lifetime: context.Lifetime);
        foreach (var field in fields) {
            if (!explicitSelection && !field.ShowInInspector) continue;
            if (!field.IsWritable) continue;
            var binding = field.CreateMultiBinding(targets, context.EditSession);
            bindings.Add(binding);
            layout.Add(FieldHost.Bind(binding, buildContext with { Units = field.Slot }, null, false, driverTarget: null));
        }
        var panel = layout.Build(context, bindings);
        return new InspectorMount(panel, () => {
            foreach (var b in bindings) b.Dispose();
        });
    }

    internal static InspectorMount Create<T, TControl>(T target, InspectorContext context) where TControl : Control, new() {
        var view = new TControl { DataContext = target };
        var mount = new InspectorMount(view);
        if (view is IInspector<T> inspector) {
            mount._unmount = inspector.Unmount;
            try {
                inspector.Mount(target, context);
            } catch {
                mount.Dispose();
                throw;
            }
        }
        return mount;
    }

    public void Dispose() => Interlocked.Exchange(ref _unmount, null)?.Invoke();
}
