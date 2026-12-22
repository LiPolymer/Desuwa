using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton {
    // Addresses survive sorting and reparenting. An empty address denotes the host property.
    readonly record struct Branch(Guid Owner, string? Key);
    readonly record struct Location(Driver Operation, Branch Parent, int Index, DriverValueKind Input, int Depth);
    readonly Dictionary<Guid, Location> _locations = [];
    readonly HashSet<Guid> _selection = [];
    readonly HashSet<Guid> _expanded = [];
    readonly HashSet<Branch> _collapsed = [];
    Guid _anchor;
    Branch _focus;
    Branch? _selectedBranch;
    static ImmutableList<Driver> _clipboard = [];
    long _countVersion = -1;
    int _nodeCount;

    int NodeCount {
        get {
            if (_countVersion == _model.Drivers.StructureVersion) return _nodeCount;
            _countVersion = _model.Drivers.StructureVersion;
            return _nodeCount = DriverTree.Walk(_model.Drivers).Count();
        }
    }

    DriverSourceDescriptor? Descriptor(Driver d) => d is VariableDriver or MissingDriver ? null : _surface.Registry.FindDriverSource(d.SourceId);
    IEnumerable<DriverSourceDescriptor> Available => _surface.Registry.DriverSources.Values
        .Where(d => _allowHostSources || d.Scope != DriverSourceScope.Host);

    Driver At(Guid id) => _locations[id].Operation;
    ImmutableList<Driver> Layers(Branch branch, DriverSlot? slot = null) => branch.Key is { } key
        ? At(branch.Owner).Stack(key) : _model.Drivers.Get((slot ?? _stackSlot!).Id);
    DriverStack StackFor(Branch branch, DriverSlot? slot = null) => branch.Key is { } key
        ? At(branch.Owner).GetStack(key) : _model.Drivers.For((slot ?? _stackSlot!).Id);
    DriverStackSlot? SlotOf(Branch branch) => branch.Key == null ? null : Descriptor(At(branch.Owner))?.Stacks.FirstOrDefault(s => s.Id == branch.Key);
    ModelField? ParamOf(Branch branch) => branch.Key == null ? null : At(branch.Owner).GetFields().FirstOrDefault(p => p.Id == branch.Key);
    string BranchLabel(Branch branch) => ParamOf(branch)?.Label ?? SlotOf(branch)?.Label ?? _stackSlot!.Label;
    bool Room(Branch branch, int count) => SlotOf(branch)?.MaxCount is not { } max || count <= max;
    int Nesting(Branch branch) => branch.Key == null ? 0 : _locations[branch.Owner].Depth;
    static int Depth(Driver d) => 1 + d.Stacks.SelectMany(s => s.Value.Operations).Select(Depth).DefaultIfEmpty().Max();
    DriverValueKind StartKind(DriverSlot slot, Branch branch) {
        if (branch.Key == null) return slot.Kind;
        if (ParamOf(branch) is { } p) return p.Default.Kind;
        if (Descriptor(At(branch.Owner))?.TransparentStack == branch.Key) return _locations[branch.Owner].Input;
        return SlotOf(branch)?.InputKind ?? slot.Kind;
    }
    DriverValueKind EndKind(DriverSlot slot, Branch branch) => branch.Key == null ? slot.Kind :
        ParamOf(branch)?.Default.Kind ?? (Descriptor(At(branch.Owner))?.TransparentStack == branch.Key
            ? InputAt(slot, -1, branch) : SlotOf(branch)?.OutputKind ?? slot.Kind);

    DriverValueKind Infer(Driver d, DriverValueKind input) {
        if (!d.IsEnabled) return input;
        if (d.SourceId == DriverSources.Variable) return Variable(d)?.Kind ?? input;
        if (Descriptor(d) is not { } desc || desc.Bypass?.Invoke(d) == true) return input;
        var signature = desc.Signature(d);
        if (!signature.Input.Accepts(input)) return input;
        if (desc.TransparentStack is not { } key) return signature.Output;
        foreach (var child in d.Stack(key)) input = Infer(child, input);
        return input;
    }
    static bool Accepts(DriverSourceDescriptor d, DriverValueKind kind) =>
        d.Input.Accepts(kind);
    DriverValueKind InputAt(DriverSlot slot, int index, Branch branch) {
        var list = Layers(branch, slot);
        var kind = StartKind(slot, branch);
        for (int i = 0; i < list.Count && (index < 0 || i < index); i++)
            kind = Infer(list[i], kind);
        return kind;
    }

    void IndexTree(DriverSlot slot) {
        _locations.Clear();
        void Visit(Branch branch, ImmutableList<Driver> list, int depth) {
            var input = StartKind(slot, branch);
            for (int i = 0; i < list.Count; i++) {
                var d = list[i];
                _locations.Add(d.Id, new(d, branch, i, input, depth));
                foreach (var (key, children) in d.Stacks) Visit(new(d.Id, key), children.Operations, depth + 1);
                input = Infer(d, input);
            }
        }
        Visit(default, _model.Drivers.Get(slot.Id), 1);
        bool Invalid(Branch b) => b.Key != null && (!_locations.ContainsKey(b.Owner) || SlotOf(b) == null && ParamOf(b) == null);
        if (Invalid(_focus)) _focus = default;
        if (_selectedBranch is { } selected && (Invalid(selected) || ParamOf(selected) != null && Layers(selected).Count == 0))
            _selectedBranch = null;
        _expanded.RemoveWhere(id => !_locations.ContainsKey(id));
        _collapsed.RemoveWhere(Invalid);
        _selection.RemoveWhere(id => !_locations.ContainsKey(id));
    }

    void SelectOnly(Guid id) {
        _selection.Clear();
        _selectedBranch = null;
        _anchor = id;
        if (id != Guid.Empty) _selection.Add(id);
    }
    void Reveal(Branch branch) {
        while (branch.Key != null) {
            _expanded.Add(branch.Owner);
            _collapsed.Remove(branch);
            branch = _locations[branch.Owner].Parent;
        }
    }
    bool Inside(Branch branch, Guid id) {
        while (branch.Key != null) {
            if (branch.Owner == id) return true;
            branch = _locations[branch.Owner].Parent;
        }
        return false;
    }
    // A selected ancestor already includes its descendants for structural operations.
    ImmutableList<Driver> SelectedRoots() {
        var items = ImmutableList.CreateBuilder<Driver>();
        foreach (var (id, loc) in _locations) {
            if (!_selection.Contains(id)) continue;
            var parent = loc.Parent;
            while (parent.Key != null && !_selection.Contains(parent.Owner)) parent = _locations[parent.Owner].Parent;
            if (parent.Key == null) items.Add(At(id));
        }
        return items.ToImmutable();
    }
    void Batch(bool? enable) {
        using var batch = _model.Drivers.Batch();
        if (enable is { } value) {
            foreach (var id in _selection) At(id).IsEnabled = value;
        } else {
            foreach (var group in SelectedRoots().GroupBy(d => d.Parent!))
                group.Key.Operations = group.Key.Operations.RemoveAll(d => _selection.Contains(d.Id));
            SelectOnly(Guid.Empty);
        }
    }
    bool Continuous(out Branch parent, out int start, out int end) {
        parent = default;
        start = end = -1;
        foreach (var id in _selection) {
            var loc = _locations[id];
            if (start < 0) parent = loc.Parent;
            if (parent != loc.Parent) return false;
            start = start < 0 ? loc.Index : Math.Min(start, loc.Index);
            end = Math.Max(end, loc.Index);
        }
        return start >= 0 && end - start + 1 == _selection.Count;
    }

    IEnumerable<(DriverSourceDescriptor Parent, DriverStackSlot Slot)> Wrappers() {
        if (!Continuous(out var branch, out var first, out var last)) yield break;
        var slot = _stackSlot!;
        var input = InputAt(slot, first, branch);
        var output = InputAt(slot, last + 1, branch);
        if (Nesting(branch) + SelectedRoots().Max(Depth) + 1 > DriverTree.MaxDepth || NodeCount >= DriverTree.MaxNodes) yield break;
        foreach (var d in Available) {
            if (!Accepts(d, input)) continue;
            foreach (var s in d.Stacks)
                if (s.AllowRangeWrapping && !(s.MaxCount < _selection.Count) && (d.TransparentStack == s.Id ||
                    d.OutputKind == output && s.InputKind == input && s.OutputKind == output)) yield return (d, s);
        }
    }
    void Wrap(DriverSourceDescriptor desc, DriverStackSlot s) {
        if (!Continuous(out var branch, out var first, out var last)) return;
        var stack = StackFor(branch);
        var items = stack.Operations.GetRange(first, last - first + 1);
        var parent = desc.Create(_stackSlot);
        using var batch = _model.Drivers.Batch();
        stack.Operations = stack.Operations.RemoveRange(first, items.Count).Insert(first, parent);
        parent.GetStack(s.Id).Operations = items;
        SelectOnly(parent.Id);
        _expanded.Add(parent.Id);
    }
    bool CanUngroup(Driver d, DriverStackSlot s) {
        var parent = _locations[d.Id].Parent;
        return d.IsEnabled && s.CanUnwrap?.Invoke(d) == true && Room(parent, Layers(parent).Count - 1 + d.Stack(s.Id).Count);
    }
    void Ungroup(Guid id, DriverStackSlot s) {
        var d = At(id);
        if (!CanUngroup(d, s)) return;
        var loc = _locations[id];
        var children = d.Stack(s.Id);
        using var batch = _model.Drivers.Batch();
        d.GetStack(s.Id).Operations = [];
        var parent = StackFor(loc.Parent);
        parent.Operations = parent.Operations.RemoveAt(loc.Index).InsertRange(loc.Index, children);
        SelectOnly(children.FirstOrDefault()?.Id ?? Guid.Empty);
    }

    bool CanPaste(Branch branch, DriverSlot? slot = null) => _clipboard.Count != 0 && Room(branch, Layers(branch, slot).Count + _clipboard.Count) &&
        Nesting(branch) + _clipboard.Max(Depth) <= DriverTree.MaxDepth &&
        NodeCount + DriverTree.Walk(_clipboard).Count() <= DriverTree.MaxNodes &&
        DriverTree.Walk(_clipboard).All(d => (d.VariableId is { } id ? Variable(d) != null &&
            (_model is not SceneVariable self || !_surface.WouldCreateVariableCycle(self.Id, id)) :
            Descriptor(d) is { } desc && (_allowHostSources || desc.Scope != DriverSourceScope.Host)));
    void Paste(Branch branch) {
        if (!CanPaste(branch)) return;
        var items = DriverTree.Copy(_clipboard, _surface.Registry);
        Reveal(branch);
        SelectOnly(items[0].Id);
        var stack = StackFor(branch);
        stack.Operations = stack.Operations.AddRange(items);
    }

    bool CanMove(Guid id, Branch to) => !Inside(to, id) && Nesting(to) + Depth(At(id)) <= DriverTree.MaxDepth &&
        (to == _locations[id].Parent || Room(to, Layers(to).Count + 1));
    void Move(Guid id, Branch to, int index) {
        if (!CanMove(id, to)) return;
        var loc = _locations[id];
        var source = StackFor(loc.Parent);
        var destination = StackFor(to);
        using var batch = _model.Drivers.Batch();
        if (source == destination) {
            if (index > loc.Index) index--;
            if (index == loc.Index) return;
            source.Operations = source.Operations.RemoveAt(loc.Index).Insert(index, loc.Operation);
        } else {
            source.Operations = source.Operations.RemoveAt(loc.Index);
            destination.Operations = destination.Operations.Insert(index, loc.Operation);
        }
        Reveal(to);
        SelectOnly(id);
    }

    // Preview only the affected lists. A drag must not reparent live operations or create history.
    bool TypeMismatch(DriverSlot slot, Location? move = null, Branch to = default, int index = 0) {
        bool invalid = false;
        DriverValueKind Visit(Branch branch, DriverValueKind input, DriverValueKind? expected) {
            var list = Layers(branch, slot);
            if (move is { } from) {
                if (branch == from.Parent) list = list.RemoveAt(from.Index);
                if (branch == to) list = list.Insert(branch == from.Parent && index > from.Index ? index - 1 : index, from.Operation);
            }
            foreach (var d in list) {
                if (!d.IsEnabled) continue;
                if (Descriptor(d) is not { } desc) {
                    input = Infer(d, input);
                    continue;
                }
                if (desc.Bypass?.Invoke(d) == true) continue;
                var signature = desc.Signature(d);
                if (!signature.Input.Accepts(input)) { invalid = true; continue; }
                foreach (var p in d.GetFields())
                    if (p.Drivable && p.Active?.Invoke(d) != false && (d.Stack(p.Id).Count != 0 || to == new Branch(d.Id, p.Id)))
                        Visit(new(d.Id, p.Id), p.Default.Kind, p.Default.Kind);
                foreach (var s in desc.Stacks)
                    if (desc.TransparentStack != s.Id) Visit(new(d.Id, s.Id), s.InputKind, s.OutputKind);
                input = desc.TransparentStack is { } key ? Visit(new(d.Id, key), input, null) : signature.Output;
            }
            if (expected != null && input != expected) invalid = true;
            return input;
        }
        Visit(default, slot.Kind, slot.Kind);
        return invalid;
    }
}
