using System.Collections.Immutable;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Scene;

internal readonly record struct BlockPosition(double X, double Y, bool Collapsed = false);
internal sealed record SavedPlacement(Guid LayoutId, string LayoutType, Placement Value);
internal sealed record DetachedBlock(ModelNode Model, Guid ParentId, int Index, ImmutableArray<SavedPlacement> Placements);

// A node owns its output stacks. They reuse the typed value/stack model without
// entering the scene variable list, parameter catalog or variable namespace.
internal sealed record SignalNode(Guid Id, string Name, ImmutableArray<SceneVariable> Outputs, Guid? HostId = null);

internal sealed record BlockBoard {
    internal static readonly BlockBoard Empty = new();
    internal ImmutableList<DetachedBlock> Detached { get; init; } = [];
    internal ImmutableList<SignalNode> Nodes { get; init; } = [];
    internal ImmutableDictionary<BlockId, BlockPosition> Layout { get; init; } = ImmutableDictionary<BlockId, BlockPosition>.Empty;
    internal bool IsEmpty => Detached.IsEmpty && Nodes.IsEmpty && Layout.IsEmpty;
    internal IEnumerable<SceneVariable> Outputs => Nodes.SelectMany(n => n.Outputs);
}
