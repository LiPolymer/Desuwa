using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;

namespace Desuwa.Framework.Scene;

// Fixed owned properties and placements have no GUID of their own. Address them
// relative to the closest stable model, never by collection index or display name.
internal readonly record struct BlockId(Guid Owner, string Path = "");
internal readonly record struct BlockPort(BlockId Block, string Field);
internal enum BlockSlot { Root, Children, Modifiers, Layout, Placement, Property, Variable, Operation }
internal sealed record SceneBlock(BlockId Id, ModelNode Model, ModelRegistration? Registration,
    BlockId? Parent, BlockSlot Slot, IReadOnlyList<DriverSlot> Inputs, Element? Element) {
    internal bool Removable => Slot is BlockSlot.Children or BlockSlot.Modifiers;
    internal DriverValueKind? Output => Model switch {
        SceneVariable v => v.Kind,
        Driver d when Registration is DriverRegistration r => r.Signature(d).Output,
        _ => null
    };
}

internal static class SceneBlocks {
    internal static Dictionary<BlockId, SceneBlock> Project(SceneDocument document, PluginRegistry registry, IPrefabResolver? prefabs = null) {
        Dictionary<BlockId, SceneBlock> blocks = [];
        Dictionary<ModelNode, BlockId> ids = new(ReferenceEqualityComparer.Instance);
        ContentGraph.Walk(document, registry, visit => {
            var model = visit.Model;
            BlockId? parent = visit.Parent != null && ids.TryGetValue(visit.Parent, out var owner) ? owner : null;
            var (id, slot) = model switch {
                Element e => (new BlockId(e.Id), e == document.Root ? BlockSlot.Root : BlockSlot.Children),
                Modifier m => (new BlockId(m.Id), BlockSlot.Modifiers),
                Arrangement a => (new BlockId(a.Id), BlockSlot.Layout),
                Placement => (new BlockId(visit.OwningElement!.Id, $"@{parent?.Owner ?? document.Board.Detached.SelectMany(d => d.Placements).First(p => p.Value == model).LayoutId:D}"), BlockSlot.Placement),
                OwnedModel { Id: Guid guid } => (new BlockId(guid), BlockSlot.Property),
                OwnedModel owned => (Child(parent!.Value, owned), BlockSlot.Property),
                SceneVariable v => (new BlockId(v.Id), BlockSlot.Variable),
                Driver d => (new BlockId(d.Id), BlockSlot.Operation),
                _ => throw new InvalidOperationException($"Unsupported block {model.GetType().Name}")
            };
            if (model is Placement) parent = new BlockId(id.Owner);
            IReadOnlyList<DriverSlot> inputs = model switch {
                SceneVariable v => [v.CreateSlot()],
                IPrefabInstance prefab when prefabs?.Resolve(prefab.PrefabId) is { } definition =>
                    definition.ResolveParameters(registry).Where(p => p.Drivable && p.Descriptor.SignalKind.HasValue)
                        .Select(p => PrefabParameters.CreateParameterSlot(p.Descriptor)).ToArray(),
                Driver d => d.GetFields().Where(f => f.Drivable).Select(f => f.CreateBoundDriverSlot() with { Id = f.Id }).ToArray(),
                _ => visit.Registration?.GetDriverSlots() ?? []
            };
            ids.Add(model, id);
            blocks.Add(id, new(id, model, visit.Registration, parent, slot, inputs, visit.OwningElement));
        });
        return blocks;

        BlockId Child(BlockId parent, OwnedModel child) {
            var block = blocks[parent];
            var key = block.Registration!.Children.Single(c => c.Get(block.Model).Any(m => ReferenceEquals(m, child))).Key;
            return new(parent.Owner, parent.Path + "/" + key);
        }
    }
}
