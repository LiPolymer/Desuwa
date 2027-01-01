using System.Collections.Immutable;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Scene;

/// <summary>Builds native signal blocks while constructing a scene or plugin prefab definition.</summary>
public sealed class SceneSignals(SceneDocument document, PluginRegistry registry) {
    /// <summary>Choose the initial detail level of an element on the wiring canvas.</summary>
    public void Collapse(Element element) {
        var root = element;
        while (root.Parent is Element parent) root = parent;
        if (root != document.Root) throw new ArgumentException("Element must belong to this scene.", nameof(element));
        var board = document.Board;
        var key = new BlockId(element.Id);
        document.Board = board with { Layout = board.Layout.SetItem(key, board.Layout.GetValueOrDefault(key) with { Collapsed = true }) };
    }

    /// <summary>Instantiate a plugin's multi-output block. Keys remain independent of localized labels.</summary>
    public IReadOnlyDictionary<string, Guid> Add(string signal, double x, double y, Guid? host = null) {
        var entry = registry.Signals[signal];
        var node = entry.Create(registry, host);
        Insert(node, x, y);
        return entry.Outputs.Select((p, i) => (p.Key, node.Outputs[i].Id)).ToDictionary(p => p.Key, p => p.Id);
    }

    /// <summary>Add a single shared processing chain. The supplied drivers transfer to the new output.</summary>
    public Guid Add(string name, DriverValue basis, ImmutableList<Driver> operations, double x, double y, Guid? host = null) {
        var output = new SceneVariable { Name = name, Kind = basis.Kind, Value = basis };
        Validate(basis.Kind, basis.Constraint, operations, output.CreateSlot(), host != null);
        output.Drivers.For(SceneVariable.ValueTarget).Operations = operations;
        Insert(new(Guid.NewGuid(), name, [output], host), x, y);
        return output.Id;
    }

    /// <summary>Set the input used when a live source has no current data, including previews.</summary>
    public void SetBase(Guid output, DriverValue value) {
        var port = document.Board.Outputs.Single(v => v.Id == output);
        if (!port.Value.SameType(value)) throw new ArgumentException("Output type mismatch.", nameof(value));
        port.Value = value;
    }

    void Insert(SignalNode node, double x, double y) {
        if (!double.IsFinite(x) || !double.IsFinite(y)) throw new ArgumentOutOfRangeException(nameof(x));
        var board = document.Board;
        BlockEdits.ValidateNode(document, registry, node);
        document.Board = board with { Nodes = board.Nodes.Add(node), Layout = board.Layout.Add(new(node.Id), new(x, y)) };
    }

    /// <summary>Connect an output to a free input with optional explicit conversion and processing steps.</summary>
    public void Connect(Guid output, ModelNode target, string field, params Driver[] after) {
        var value = document.Board.Outputs.FirstOrDefault(v => v.Id == output) ?? throw new ArgumentException("Unknown output.", nameof(output));
        var block = SceneBlocks.Project(document, registry).Values.SingleOrDefault(b => b.Model == target)
            ?? throw new ArgumentException("Target must belong to this scene.", nameof(target));
        var input = block.Inputs.Single(i => i.Id == field);
        var owner = target;
        while (owner.ParentNode is { } parent) owner = parent;
        if (owner is SceneVariable destination && DriverGraph.WouldCreateCycle(document.Variables.Concat(document.Board.Outputs), destination.Id, output))
            throw new InvalidOperationException("Connection would create a cycle.");
        Validate(value.Kind, value.Value.Constraint, after, input, block.Element != null);
        var stack = BlockEdits.Input(block, field);
        if (stack.Operations.Count != 0) throw new InvalidOperationException("Input already has a stack.");
        stack.Operations = [new VariableDriver(output) { PortKind = value.Kind }, .. after];
    }

    void Validate(DriverValueKind kind, ResourceConstraint? constraint, IEnumerable<Driver> steps, DriverSlot input, bool bound) {
        foreach (var step in steps) {
            var entry = registry.Drivers[step.SourceId];
            if (!bound && entry.Scope == DriverSourceScope.Host) throw new InvalidOperationException("A host is required.");
            if (!step.IsEnabled || entry.Bypass?.Invoke(step) == true) continue;
            var signature = entry.Signature(step);
            if (!signature.Input.Accepts(kind)) throw new InvalidOperationException($"{step.SourceId} cannot consume {kind}.");
            Check(entry.InputConstraint);
            kind = signature.Output;
            constraint = entry.OutputConstraint;
        }
        if (kind != input.Kind) throw new InvalidOperationException($"Expected {input.Kind}, received {kind}.");
        Check(input.Constraint);
        void Check(ResourceConstraint? required) {
            if (required != null && (constraint == null || required.AcceptsOutput(constraint) == ResourceCompatibility.Incompatible))
                throw new InvalidOperationException($"Expected {required.Name} resource.");
        }
    }
}
