using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Prefabs;

/// <summary>
/// Reference instance pointing to an Element Prefab by ID, with per-instance overrides
/// for the prefab's exposed variables.
/// </summary>
public sealed partial class PrefabElement : Element {
    public const string VariableSlotPrefix = "var:";

    [ObservableProperty] public partial Guid PrefabId { get; set; }

    [ObservableProperty]
    public partial ImmutableDictionary<Guid, DriverValue> Overrides { get; set; }
        = ImmutableDictionary<Guid, DriverValue>.Empty;

    public override PresentationActivity Activity => PresentationActivity.Animated | PresentationActivity.Pointer;

    public static string SlotIdFor(Guid variableId) => $"{VariableSlotPrefix}{variableId:D}";

    public static bool TryParseVariableId(string slotId, out Guid variableId) {
        variableId = Guid.Empty;
        return slotId.StartsWith(VariableSlotPrefix, StringComparison.Ordinal) &&
               Guid.TryParse(slotId.AsSpan(VariableSlotPrefix.Length), out variableId);
    }

    public static DriverSlot CreateSlotForVariable(PrefabElement element, SceneVariable variable) {
        var slotId = SlotIdFor(variable.Id);
        var label = string.IsNullOrWhiteSpace(variable.Name) ? "变量" : variable.Name;
        var slot = variable.Kind switch {
            DriverValueKind.Vector2 => DriverSlot.Vector2(slotId, label, variable.Min, variable.Max, variable.Unit, variable.DisplayScale, .1)
                with { Clamp = variable.Clamp },
            DriverValueKind.Bool => DriverSlot.Bool(slotId, label),
            DriverValueKind.Color => DriverSlot.Color(slotId, label),
            DriverValueKind.String => DriverSlot.String(slotId, label),
            _ => DriverSlot.Number(slotId, label,
                min: variable.Clamp ? variable.Min : double.NegativeInfinity,
                max: variable.Clamp ? variable.Max : double.PositiveInfinity,
                unit: variable.Unit,
                displayScale: variable.DisplayScale,
                clamp: variable.Clamp,
                minAmount: -Math.Max(100, Math.Abs(variable.Max - variable.Min)),
                maxAmount: Math.Max(100, Math.Abs(variable.Max - variable.Min)),
                defaultAmount: 1)
        };
        return slot with {
            ReadBase = model => {
                var target = (PrefabElement)model;
                return target.Overrides.TryGetValue(variable.Id, out var ov) && !ov.IsSnapshot && ov.Kind == variable.Kind
                    ? ov : variable.Value;
            }
        };
    }

    public void SetOverride(Guid variableId, DriverValue value) =>
        Overrides = Overrides.SetItem(variableId, value);

    public void RemoveOverride(Guid variableId) {
        if (Overrides.ContainsKey(variableId))
            Overrides = Overrides.Remove(variableId);
    }

    public void ClearOverrides() {
        if (!Overrides.IsEmpty)
            Overrides = ImmutableDictionary<Guid, DriverValue>.Empty;
    }
}
