using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Driving;

/// <summary>
/// Scene-global named variable whose base value may be static or driven by
/// global signal sources and other scene variables (forming a DAG).
/// </summary>
public sealed partial class SceneVariable : ObservableObject, IDrivable {
    public const string ValueTarget = "value";

    public Guid Id { get; internal set; } = Guid.NewGuid();
    internal SceneDocument? Owner { get; set; }

    [ObservableProperty] public partial string Name { get; set; } = "新变量";
    [ObservableProperty] public partial DriverValueKind Kind { get; set; } = DriverValueKind.Number;
    [ObservableProperty] public partial DriverValue Value { get; set; } = DriverValue.Zero;
    [ObservableProperty] public partial string Unit { get; set; } = string.Empty;
    [ObservableProperty] public partial double Min { get; set; } = -100;
    [ObservableProperty] public partial double Max { get; set; } = 100;
    [ObservableProperty] public partial bool Clamp { get; set; }
    [ObservableProperty] public partial ImmutableList<ValueDriver> Drivers { get; set; } = [];

    partial void OnKindChanged(DriverValueKind value) {
        if (Value.Kind != value)
            Value = DriverValue.DefaultFor(value);
    }

    internal DriverSlot CreateSlot() => Kind switch {
        DriverValueKind.Bool => DriverSlot.Bool(ValueTarget, Name),
        DriverValueKind.Color => DriverSlot.Color(ValueTarget, Name),
        DriverValueKind.String => DriverSlot.String(ValueTarget, Name),
        _ => DriverSlot.Number(ValueTarget, Name,
            min: Clamp ? Min : double.NegativeInfinity,
            max: Clamp ? Max : double.PositiveInfinity,
            unit: Unit,
            clamp: Clamp,
            minAmount: -Math.Max(100, Math.Abs(Max - Min)),
            maxAmount: Math.Max(100, Math.Abs(Max - Min)),
            defaultAmount: 1)
    };
}

public sealed class VariableCollection : OwnedCollection<SceneVariable> {
    readonly SceneDocument _owner;

    internal VariableCollection(SceneDocument owner) => _owner = owner;

    private protected override void Attach(SceneVariable item) {
        if (item.Owner != null)
            throw new InvalidOperationException("Variable already belongs to a scene document.");
        if (this.Any(existing => existing.Id == item.Id))
            throw new InvalidOperationException($"Duplicate variable ID '{item.Id}'.");
        item.Owner = _owner;
    }

    private protected override void Detach(SceneVariable item) => item.Owner = null;

    public Dictionary<Guid, int> CountReferences() {
        var counts = new Dictionary<Guid, int>();
        void AddFrom(IDrivable drivable) {
            foreach (var d in drivable.Drivers) {
                if (d.SourceId == DriverSources.Variable && d.VariableId is { } id)
                    counts[id] = counts.GetValueOrDefault(id) + 1;
            }
        }
        void Walk(Element element) {
            AddFrom(element);
            foreach (var m in element.Modifiers)
                AddFrom(m);
            if (element is IContainer c) {
                AddFrom(c.Arrangement);
                if (c.Children.Placements.TryGetValue(c.Arrangement, out var placements)) {
                    foreach (var p in placements.Values)
                        AddFrom(p);
                }
                foreach (var child in c.Children)
                    Walk(child);
            }
        }
        foreach (var v in this)
            AddFrom(v);
        Walk(_owner.Root);
        return counts;
    }
}
