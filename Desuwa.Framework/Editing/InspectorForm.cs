using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Editing;

/// <summary>
/// Declarative inspector layout shared by all instances of a registration.
/// Automatically renders BOTH single-target (<see cref="ModelBinding{T}"/>) and multi-target
/// (<see cref="MultiBinding{T}"/>) inspectors from a single declaration.
/// </summary>
public sealed class InspectorForm<T> where T : class {
    readonly List<Item> _items = [];
    readonly bool _row;

    internal InspectorForm(bool row = false) => _row = row;

    internal bool CanRenderMulti => _items.Any(item => item.SupportsMulti);

    public void Field(ModelField field, string? label = null, bool stacked = false) => Field(field.Id, label, stacked);

    public void Field(string fieldId, string? label = null, bool stacked = false) {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldId);
        _items.Add(new Item(
            SupportsMulti: true,
            RenderSingle: mount => {
                var field = ResolveField(mount.Fields, fieldId);
                var binding = field.CreateModelBinding((IDrivable)mount.Targets[0], mount.Context.EditSession);
                mount.Disposables.Add(binding);
                var buildCtx = new EditorBuildContext(mount.Context.Services, field.Slot, mount.Context, mount.Context.Lifetime);
                return FieldHost.Bind(binding, buildCtx, label, _row || stacked, (IDrivable)mount.Targets[0]);
            },
            RenderMulti: mount => {
                var field = ResolveField(mount.Fields, fieldId);
                var drivables = ToDrivables(mount.Targets);
                var binding = field.CreateMultiBinding(drivables, mount.Context.EditSession);
                mount.Disposables.Add(binding);
                var buildCtx = new EditorBuildContext(mount.Context.Services, field.Slot, mount.Context, mount.Context.Lifetime);
                return FieldHost.Bind(binding, buildCtx, label, _row || stacked, driverTarget: null);
            }));
    }

    /// <summary>Embeds a permanent owned child's inspector or composite value editor.</summary>
    public void Owned<TChild>(Func<T, TChild> get, string? label = null) where TChild : OwnedModel {
        ArgumentNullException.ThrowIfNull(get);
        _items.Add(new Item(
            SupportsMulti: true,
            RenderSingle: mount => {
                var child = get(mount.Targets[0]);
                var control = mount.Context.EditOwned(child);
                return WrapOwned(control, label);
            },
            RenderMulti: mount => {
                var children = new TChild[mount.Targets.Count];
                for (int i = 0; i < mount.Targets.Count; i++) children[i] = get(mount.Targets[i]);
                var control = mount.Context.TryEditOwnedMulti(children);
                return control == null ? null : WrapOwned(control, label);
            }));
    }

    /// <summary>Embeds a replaceable <see cref="OwnedSlot{TChild}"/> when populated.</summary>
    public void Owned<TChild>(Func<T, OwnedSlot<TChild>> get, string? label = null) where TChild : OwnedModel {
        ArgumentNullException.ThrowIfNull(get);
        _items.Add(new Item(
            SupportsMulti: true,
            RenderSingle: mount => {
                var child = get(mount.Targets[0]).Value;
                if (child == null) return null;
                var control = mount.Context.EditOwned(child);
                return WrapOwned(control, label);
            },
            RenderMulti: mount => {
                var children = new TChild[mount.Targets.Count];
                Type? commonType = null;
                for (int i = 0; i < mount.Targets.Count; i++) {
                    var child = get(mount.Targets[i]).Value;
                    if (child == null) return null;
                    if (commonType == null) commonType = child.GetType();
                    else if (child.GetType() != commonType) return null;
                    children[i] = child;
                }
                var control = mount.Context.TryEditOwnedMulti(children);
                return control == null ? null : WrapOwned(control, label);
            }));
    }

    public void Row(Action<InspectorForm<T>> build) {
        ArgumentNullException.ThrowIfNull(build);
        var row = new InspectorForm<T>(row: true);
        build(row);
        _items.Add(new Item(row.CanRenderMulti, (mount, multi, layout) =>
            layout.AddRow(row.RenderItems(mount, multi))));
    }

    public void Group(string title, Action<InspectorForm<T>> build) {
        ArgumentNullException.ThrowIfNull(build);
        var group = new InspectorForm<T>();
        build(group);
        _items.Add(new Item(
            SupportsMulti: group.CanRenderMulti,
            RenderSingle: mount => WrapGroup(title, group.Render(mount, multi: false)),
            RenderMulti: mount => WrapGroup(title, group.Render(mount, multi: true))));
    }

    /// <summary>Single-target custom block (omitted in multi-select). Tie external subscriptions to context.Lifetime.</summary>
    public void Custom(Func<T, InspectorContext, Control> create) {
        ArgumentNullException.ThrowIfNull(create);
        _items.Add(new Item(
            SupportsMulti: false,
            RenderSingle: mount => create(mount.Targets[0], mount.Context),
            RenderMulti: static _ => null));
    }

    /// <summary>Multi-capable custom block invoked for both single and multi selections.</summary>
    public void CustomMulti(Func<IReadOnlyList<T>, InspectorContext, Control?> create) {
        ArgumentNullException.ThrowIfNull(create);
        _items.Add(new Item(
            SupportsMulti: true,
            RenderSingle: mount => create(mount.Targets, mount.Context),
            RenderMulti: mount => create(mount.Targets, mount.Context)));
    }

    static ModelField ResolveField(IReadOnlyList<ModelField> fields, string fieldId) =>
        fields.FirstOrDefault(f => f.Id == fieldId && f.IsWritable)
            ?? throw new InvalidOperationException($"Unknown inspector field '{typeof(T).Name}.{fieldId}'.");

    static IDrivable[] ToDrivables(IReadOnlyList<T> targets) {
        var result = new IDrivable[targets.Count];
        for (int i = 0; i < targets.Count; i++) result[i] = (IDrivable)targets[i];
        return result;
    }

    static Control WrapOwned(Control control, string? label) {
        if (string.IsNullOrWhiteSpace(label)) return control;
        return new StackPanel {
            Spacing = 4,
            Children = {
                new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeight.Medium },
                control
            }
        };
    }

    static Control? WrapGroup(string title, StackPanel body) {
        if (body.Children.Count == 0) return null;
        var group = new StackPanel {
            Spacing = 6,
            Children = {
                new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeight.SemiBold },
                body
            }
        };
        InspectorLayout.WatchVisibility(body, () => group.IsVisible = body.Children.Any(static c => c.IsVisible));
        return group;
    }

    sealed record Item(bool SupportsMulti, Action<Mount, bool, InspectorLayout> Render) {
        public Item(bool SupportsMulti, Func<Mount, Control?> RenderSingle, Func<Mount, Control?> RenderMulti)
            : this(SupportsMulti, (mount, multi, layout) => {
                var control = multi ? RenderMulti(mount) : RenderSingle(mount);
                if (control != null) layout.Add(control);
            }) { }
    }

    sealed record Mount(
        IReadOnlyList<T> Targets,
        InspectorContext Context,
        IReadOnlyList<ModelField> Fields,
        List<IDisposable> Disposables);

    InspectorLayout RenderItems(Mount mount, bool multi) {
        var layout = new InspectorLayout(_row);
        foreach (var item in _items) item.Render(mount, multi, layout);
        return layout;
    }

    StackPanel Render(Mount mount, bool multi) =>
        RenderItems(mount, multi).Build(mount.Context, mount.Disposables);

    internal InspectorMount CreateSingle(T model, InspectorContext context, IReadOnlyList<ModelField> fields) {
        var mount = new Mount([model], context, fields, []);
        var view = Render(mount, multi: false);
        view.DataContext = model;
        return new InspectorMount(view, () => {
            foreach (var d in mount.Disposables) d.Dispose();
        });
    }

    internal InspectorMount CreateMulti(IReadOnlyList<T> targets, InspectorContext context, IReadOnlyList<ModelField> fields) {
        var mount = new Mount(targets, context, fields, []);
        var view = Render(mount, multi: true);
        return new InspectorMount(view, () => {
            foreach (var d in mount.Disposables) d.Dispose();
        });
    }
}
