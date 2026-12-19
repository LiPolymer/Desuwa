using System.Text.Json.Nodes;
using Avalonia.Controls;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Assets;

namespace Desuwa.Framework.Plugins;

public abstract class InspectorBuilder<T, TBuilder> where T : class where TBuilder : InspectorBuilder<T, TBuilder> {
    private protected readonly PluginRegistration Entry;
    readonly bool _placement;

    private protected InspectorBuilder(PluginRegistration entry, bool placement = false) {
        Entry = entry;
        _placement = placement;
    }

    public TBuilder FileSlot(FileSlotType type, Func<T, FileReference?> get, Action<T, FileReference?> set) {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        Entry.AddReference(new FileSlotBinding(type, model => get((T)model), (model, value) => set((T)model, value)), _placement);
        return (TBuilder)this;
    }

    // The state codec persists this ID with AssetId.Write; the getter covers unsaved edits.
    public TBuilder AssetSlot(string name, Func<T, AssetId?> get) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(get);
        Entry.AddReference(new AssetSlotBinding(name, model => get((T)model)), _placement);
        return (TBuilder)this;
    }

    public TBuilder State(Action<T, JsonObject> write, Action<T, JsonObject> read) {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(read);
        Entry.AddState(write, read, _placement);
        return (TBuilder)this;
    }

    public TBuilder Inspector<TControl>(string? title = null) where TControl : Control, new() {
        Entry.AddInspector(new InspectorRegistration(title, static (targets, context) => {
            if (targets.Count != 1)
                throw new InvalidOperationException("A single inspector requires one target.");
            return InspectorMount.Create<T, TControl>((T)targets[0], context);
        }), _placement, multi: false);
        return (TBuilder)this;
    }

    public TBuilder MultiInspector<TControl>(string? title = null) where TControl : Control, new() {
        Entry.AddInspector(new InspectorRegistration(title, static (targets, context) => {
            var typed = new T[targets.Count];
            for (int i = 0; i < targets.Count; i++)
                typed[i] = (T)targets[i];
            return InspectorMount.Create<IReadOnlyList<T>, TControl>(Array.AsReadOnly(typed), context);
        }), _placement, multi: true);
        return (TBuilder)this;
    }
}

public sealed class PlacementBuilder<T> : InspectorBuilder<T, PlacementBuilder<T>> where T : Placement {
    internal PlacementBuilder(PluginRegistration entry) : base(entry, placement: true) { }
}
