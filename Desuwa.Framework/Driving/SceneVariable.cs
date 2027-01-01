using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Driving;

/// <summary>
/// Scene-global named variable whose base value may be static or driven by
/// global signal sources and other scene variables (forming a DAG).
/// </summary>
public sealed partial class SceneVariable : ModelNode {
    public const string ValueTarget = "value";

    public SceneVariable() : this(Guid.NewGuid()) { }

    public SceneVariable(Guid id) {
        if (id == Guid.Empty) throw new ArgumentException("Variable ID cannot be empty.", nameof(id));
        Id = id;
    }

    public Guid Id { get; internal set; }
    internal SceneDocument? Owner { get; set; }

    [ObservableProperty] public partial string Name { get; set; } = "新变量";
    [ObservableProperty] public partial DriverValueKind Kind { get; set; } = DriverValueKind.Number;
    [ObservableProperty] public partial DriverValue Value { get; set; } = DriverValue.Zero;
    [ObservableProperty] public partial string Unit { get; set; } = string.Empty;
    public double DisplayScale { get; init; } = 1;
    [ObservableProperty] public partial double Min { get; set; } = -100;
    [ObservableProperty] public partial double Max { get; set; } = 100;
    [ObservableProperty] public partial bool Clamp { get; set; }
    [ObservableProperty] public partial bool IsExposed { get; set; }

    partial void OnKindChanged(DriverValueKind value) {
        if (Value.Kind != value)
            Value = DriverValue.DefaultFor(value);
    }

    public DriverSlot CreateSlot() {
        string label = string.IsNullOrWhiteSpace(Name) ? "变量" : Name;
        var slot = Kind switch {
            DriverValueKind.Vector2 => DriverSlot.Vector2(ValueTarget, label, Min, Max, Unit, DisplayScale, .1)
                with { Clamp = Clamp },
            DriverValueKind.Bool => DriverSlot.Bool(ValueTarget, label),
            DriverValueKind.Color => DriverSlot.Color(ValueTarget, label),
            DriverValueKind.String => DriverSlot.String(ValueTarget, label),
            DriverValueKind.Resource => DriverSlot.Resource(ValueTarget, label, Value.Constraint!),
            _ => DriverSlot.Number(ValueTarget, label,
                min: Clamp ? Min : double.NegativeInfinity,
                max: Clamp ? Max : double.PositiveInfinity,
                unit: Unit,
                displayScale: DisplayScale,
                clamp: Clamp,
                minAmount: -Math.Max(100, Math.Abs(Max - Min)),
                maxAmount: Math.Max(100, Math.Abs(Max - Min)),
                defaultAmount: 1)
        };
        return slot with { ReadBase = static model => ((SceneVariable)model).Value };
    }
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

    public Dictionary<Guid, int> CountReferences(PluginRegistry registry) {
        var counts = new Dictionary<Guid, int>();
        VisitReferences(registry, (id, _, _, _) => counts[id] = counts.GetValueOrDefault(id) + 1);
        return counts;
    }

    // Disabled drivers and inactive layouts are still saved and can be reactivated.
    public void VisitReferences(PluginRegistry registry, Action<Guid, IDrivable, Element?, string> visit) {
        VisitDrivers((driver, model, element, slot) => {
            if (driver is not VariableDriver { PortKind: not null } && driver.VariableId is { } id)
                visit(id, model, element, slot);
        });
        ContentGraph.VisitReferences(_owner, registry, hit => {
            if (hit.Reference is { Kind: ReferenceKind.Variable, TargetId: { } id } && hit.Owner is not VariableDriver)
                visit(id, hit.Owner, hit.OwningElement, hit.SlotName);
        });
    }

    public bool HasUnknownReferences() {
        bool unknown = false;
        VisitDrivers((driver, _, _, _) => unknown |= driver is MissingDriver);
        return unknown;
    }

    void VisitDrivers(Action<Driver, IDrivable, Element?, string> visit) {
        void AddFrom(ModelNode model, Element? element) {
            foreach (var child in model.OwnedChildren) AddFrom(child, element);
            if (model.Drivers.Count == 0) return;
            foreach (var (slot, stack) in model.Drivers)
                foreach (var driver in DriverTree.Walk(stack.Operations)) {
                    visit(driver, model, element, slot);
                    foreach (var child in driver.OwnedChildren) AddFrom(child, element);
                }
        }

        void Walk(Element element) {
            AddFrom(element, element);
            foreach (var modifier in element.Modifiers)
                AddFrom(modifier, element);
            if (element is not IContainer container) return;
            AddFrom(container.Arrangement, element);
            foreach (var (layout, placements) in container.Children.Placements) {
                if (layout != container.Arrangement)
                    AddFrom(layout, element);
                foreach (var child in container.Children)
                    if (placements.TryGetValue(child.Id, out var placement))
                        AddFrom(placement, child);
            }
            foreach (var child in container.Children)
                Walk(child);
        }
        foreach (var variable in this)
            AddFrom(variable, null);
        Walk(_owner.Root);
        foreach (var block in _owner.Board.Detached) {
            if (block.Model is Element element) Walk(element);
            else AddFrom(block.Model, null);
            foreach (var saved in block.Placements) AddFrom(saved.Value, block.Model as Element);
        }
        foreach (var node in _owner.Board.Nodes)
            foreach (var output in node.Outputs) AddFrom(output, null);
    }
}
