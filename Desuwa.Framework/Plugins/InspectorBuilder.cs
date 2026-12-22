using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;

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

    /// <summary>Declare an editor independently of the state codec. Only opt-in fields receive a driver slot.</summary>
    public TBuilder Field(DriverParameter parameter, Func<T, DriverValue> get, Action<T, DriverValue> set) {
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        parameter.Validate();
        var p = parameter with { Getter = model => get((T)model), Setter = (model, value) => set((T)model, value) };
        Entry.AddField(p, _placement);
        if (p.Drivable)
            Drive(new DriverSlot(p.Id, p.Label, p.Default.Kind, Min: p.Min, Max: p.Max, DisplayScale: p.DisplayScale,
                SmallChange: p.Step, DragStep: p.Step) { ReadBase = p.Getter });
        return (TBuilder)this;
    }

    public TBuilder Drive(DriverSlot slot) {
        ArgumentNullException.ThrowIfNull(slot);
        Entry.AddDriverSlot(slot, _placement);
        return (TBuilder)this;
    }

    public TBuilder DriveNumber(
        string id,
        string label,
        double min = double.NegativeInfinity,
        double max = double.PositiveInfinity,
        string unit = "",
        bool clamp = true,
        double displayScale = 1,
        double? minAmount = null,
        double? maxAmount = null,
        double defaultAmount = 10,
        double smallChange = 1,
        double largeChange = 10,
        double dragStep = 0.1,
        string format = "0.##",
        Func<T, double>? readBase = null) =>
        Drive(DriverSlot.Number(id, label, min, max, unit, clamp, displayScale, minAmount, maxAmount,
            defaultAmount, smallChange, largeChange, dragStep, format) with {
            ReadBase = readBase == null ? null : model => DriverValue.FromNumber(readBase((T)model))
        });

    public TBuilder DriveVector(string id, string label, Func<T, Avalonia.Vector> readBase,
        double min = double.NegativeInfinity, double max = double.PositiveInfinity, string unit = "",
        double displayScale = 1, double smallChange = 1, string format = "0.##") =>
        Drive(DriverSlot.Vector2(id, label, min, max, unit, displayScale, smallChange, format) with {
            ReadBase = model => DriverValue.FromVector(readBase((T)model))
        });

    public TBuilder DriveBool(string id, string label, Func<T, bool>? readBase = null) =>
        Drive(DriverSlot.Bool(id, label) with {
            ReadBase = readBase == null ? null : model => DriverValue.FromBool(readBase((T)model))
        });

    public TBuilder DriveColor(string id, string label, Func<T, Color>? readBase = null) =>
        Drive(DriverSlot.Color(id, label) with {
            ReadBase = readBase == null ? null : model => DriverValue.FromColor(readBase((T)model))
        });

    public TBuilder DriveString(string id, string label, Func<T, string>? readBase = null) =>
        Drive(DriverSlot.String(id, label) with {
            ReadBase = readBase == null ? null : model => DriverValue.FromString(readBase((T)model))
        });

    public TBuilder State(Action<T, JsonObject, DriverStateContext> write, Action<T, JsonObject, DriverStateContext> read) {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(read);
        Entry.AddState(write, read, _placement);
        return (TBuilder)this;
    }

    public TBuilder State(Action<T, JsonObject> write, Action<T, JsonObject> read) {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(read);
        Entry.AddState<T>((model, data, _) => write(model, data), (model, data, _) => read(model, data), _placement);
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
