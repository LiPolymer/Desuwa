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
    [ObservableProperty] public partial Guid PrefabId { get; set; }

    [ObservableProperty]
    public partial ImmutableDictionary<Guid, DriverValue> Overrides { get; set; }
        = ImmutableDictionary<Guid, DriverValue>.Empty;

    public override PresentationActivity Activity => PresentationActivity.Animated | PresentationActivity.Pointer;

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
