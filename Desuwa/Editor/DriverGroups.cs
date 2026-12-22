using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Desuwa.Framework.Driving;

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton {
    // Addresses survive sorting and reparenting. An empty address denotes the host property.
    readonly record struct Branch(Guid Owner, string? Key);
    readonly record struct Location(Branch Parent, int Index, DriverValueKind Input, int Depth);
    readonly Dictionary<Guid, Location> _locations = [];
    readonly HashSet<Guid> _selection = [];
    readonly HashSet<Guid> _expanded = [];
    readonly HashSet<Branch> _collapsed = [];
    Guid _anchor;
    Branch _focus;
    Branch? _selectedBranch;
    static ImmutableList<ValueDriver> _clipboard = [];

    DriverSourceDescriptor? Descriptor(ValueDriver d) => _surface.Registry.FindDriverSource(d.SourceId);
    IEnumerable<DriverSourceDescriptor> Available => _surface.Registry.DriverSources.Values.Select(f => f.Descriptor)
        .Where(d => _allowHostSources || d.Scope != DriverSourceScope.Host);

    ImmutableList<ValueDriver> Layers(Branch branch, ImmutableList<ValueDriver>? root = null) {
        if (branch.Key == null) return root ?? _model.Drivers;
        return At(branch.Owner, root).Stack(branch.Key);
    }

    ValueDriver At(Guid id, ImmutableList<ValueDriver>? root = null) {
        var loc = _locations[id];
        return Layers(loc.Parent, root)[loc.Index];
    }

    ImmutableList<ValueDriver> Replace(Branch branch, ImmutableList<ValueDriver> next, ImmutableList<ValueDriver>? root = null) {
        while (branch.Key != null) {
            var loc = _locations[branch.Owner];
            var parent = Layers(loc.Parent, root);
            next = parent.SetItem(loc.Index, parent[loc.Index].WithStack(branch.Key, next));
            branch = loc.Parent;
        }
        return next;
    }

    void SetLayers(ImmutableList<ValueDriver> next, Branch branch) => _model.Drivers = Replace(branch, next);
    DriverStackSlot? SlotOf(Branch branch) => branch.Key == null ? null : Descriptor(At(branch.Owner))?.Stacks.FirstOrDefault(s => s.Id == branch.Key);
    DriverParameter? ParamOf(Branch branch) => branch.Key == null ? null : Descriptor(At(branch.Owner))?.Parameters.FirstOrDefault(p => p.StackId == branch.Key);
    string BranchLabel(Branch branch) => ParamOf(branch)?.Label ?? SlotOf(branch)?.Label ?? _stackSlot!.Label;
    bool Room(Branch branch, int count) => SlotOf(branch)?.MaxCount is not { } max || count <= max;
    int Nesting(Branch branch) => branch.Key == null ? 0 : _locations[branch.Owner].Depth;
    static int Depth(ValueDriver d) => 1 + d.Stacks.Values.SelectMany(s => s).Select(Depth).DefaultIfEmpty().Max();
    DriverValueKind StartKind(DriverSlot slot, Branch branch) {
        if (branch.Key == null) return slot.Kind;
        if (ParamOf(branch) is { } p) return p.Default.Kind;
        if (Descriptor(At(branch.Owner))?.TransparentStack == branch.Key) return _locations[branch.Owner].Input;
        return SlotOf(branch)?.InputKind ?? slot.Kind;
    }
    DriverValueKind EndKind(DriverSlot slot, Branch branch) => branch.Key == null ? slot.Kind :
        ParamOf(branch)?.Default.Kind ?? (Descriptor(At(branch.Owner))?.TransparentStack == branch.Key
            ? InputAt(slot, -1, branch) : SlotOf(branch)?.OutputKind ?? slot.Kind);

    DriverValueKind Infer(ValueDriver d, DriverValueKind input) {
        if (!d.Enabled) return input;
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
        var list = Layers(branch);
        var kind = StartKind(slot, branch);
        for (int i = 0; i < list.Count && (index < 0 || i < index); i++)
            if (list[i].Target == slot.Id) kind = Infer(list[i], kind);
        return kind;
    }

    void IndexTree(DriverSlot slot) {
        _locations.Clear();
        void Visit(Branch branch, ImmutableList<ValueDriver> list, int depth) {
            var input = StartKind(slot, branch);
            for (int i = 0; i < list.Count; i++) {
                var d = list[i];
                if (d.Target != slot.Id) continue;
                _locations.Add(d.Id, new(branch, i, input, depth));
                foreach (var (key, children) in d.Stacks) Visit(new(d.Id, key), children, depth + 1);
                input = Infer(d, input);
            }
        }
        Visit(default, _model.Drivers, 1);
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
    ImmutableList<ValueDriver> SelectedRoots() {
        var items = ImmutableList.CreateBuilder<ValueDriver>();
        foreach (var (id, loc) in _locations) {
            if (!_selection.Contains(id)) continue;
            var parent = loc.Parent;
            while (parent.Key != null && !_selection.Contains(parent.Owner)) parent = _locations[parent.Owner].Parent;
            if (parent.Key == null) items.Add(At(id));
        }
        return items.ToImmutable();
    }
    ImmutableList<ValueDriver> EditSelected(ImmutableList<ValueDriver> items, bool? enabled) {
        var result = items;
        for (int i = items.Count - 1; i >= 0; i--) {
            var d = items[i];
            if (_selection.Contains(d.Id) && !enabled.HasValue) { result = result.RemoveAt(i); continue; }
            var edited = _selection.Contains(d.Id) ? d with { Enabled = enabled!.Value } : d;
            foreach (var (key, children) in d.Stacks) {
                var updated = EditSelected(children, enabled);
                if (updated != children) edited = edited.WithStack(key, updated);
            }
            if (edited != d) result = result.SetItem(i, edited);
        }
        return result;
    }
    void Batch(bool? enable) {
        var next = EditSelected(_model.Drivers, enable);
        if (enable == null) SelectOnly(Guid.Empty);
        _model.Drivers = next;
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
        if (start < 0) return false;
        var list = Layers(parent);
        for (int i = start; i <= end; i++)
            if (list[i].Target == _stackSlot!.Id && !_selection.Contains(list[i].Id)) return false;
        return true;
    }

    IEnumerable<(DriverSourceDescriptor Parent, DriverStackSlot Slot)> Wrappers() {
        if (!Continuous(out var branch, out var first, out var last)) yield break;
        var slot = _stackSlot!;
        var input = InputAt(slot, first, branch);
        var output = InputAt(slot, last + 1, branch);
        if (Nesting(branch) + SelectedRoots().Max(Depth) + 1 > DriverTree.MaxDepth || DriverTree.Walk(_model.Drivers).Count() >= DriverTree.MaxNodes) yield break;
        foreach (var d in Available) {
            if (!Accepts(d, input)) continue;
            foreach (var s in d.Stacks)
                if (s.AllowRangeWrapping && !(s.MaxCount < _selection.Count) && (d.TransparentStack == s.Id ||
                    d.OutputKind == output && s.InputKind == input && s.OutputKind == output)) yield return (d, s);
        }
    }
    void Wrap(DriverSourceDescriptor desc, DriverStackSlot s) {
        if (!Continuous(out var branch, out var first, out _)) return;
        var items = SelectedRoots();
        var next = Layers(branch).RemoveAll(d => _selection.Contains(d.Id));
        var parent = new ValueDriver(_stackSlot!.Id, desc.Id);
        parent = (desc.Initialize?.Invoke(_stackSlot, parent) ?? parent).WithStack(s.Id, items);
        SelectOnly(parent.Id);
        _expanded.Add(parent.Id);
        SetLayers(next.Insert(first, parent), branch);
    }
    bool CanUngroup(ValueDriver d, DriverStackSlot s) {
        var parent = _locations[d.Id].Parent;
        return d.Enabled && s.CanUnwrap?.Invoke(d) == true && Room(parent, Layers(parent).Count - 1 + d.Stack(s.Id).Count);
    }
    void Ungroup(Guid id, DriverStackSlot s) {
        var d = At(id);
        if (!CanUngroup(d, s)) return;
        var loc = _locations[id];
        var children = d.Stack(s.Id);
        SelectOnly(children.FirstOrDefault()?.Id ?? Guid.Empty);
        SetLayers(Layers(loc.Parent).RemoveAt(loc.Index).InsertRange(loc.Index, children), loc.Parent);
    }

    bool CanPaste(Branch branch) => _clipboard.Count != 0 && Room(branch, Layers(branch).Count + _clipboard.Count) &&
        Nesting(branch) + _clipboard.Max(Depth) <= DriverTree.MaxDepth &&
        DriverTree.Walk(_model.Drivers).Count() + DriverTree.Walk(_clipboard).Count() <= DriverTree.MaxNodes &&
        DriverTree.Walk(_clipboard).All(d => (d.VariableId is { } id ? Variable(d) != null &&
            (_model is not SceneVariable self || !_surface.WouldCreateVariableCycle(self.Id, id)) :
            Descriptor(d) is { } desc && (_allowHostSources || desc.Scope != DriverSourceScope.Host)));
    void Paste(Branch branch) {
        if (!CanPaste(branch)) return;
        var items = _clipboard.ConvertAll(d => DriverTree.Copy(d, _stackSlot!.Id));
        Reveal(branch);
        SelectOnly(items[0].Id);
        SetLayers(Layers(branch).AddRange(items), branch);
    }

    bool CanMove(Guid id, Branch to) => !Inside(to, id) && Nesting(to) + Depth(At(id)) <= DriverTree.MaxDepth &&
        (to == _locations[id].Parent || Room(to, Layers(to).Count + 1));
    ImmutableList<ValueDriver> Moved(Guid id, Branch to, int index) {
        var loc = _locations[id];
        var moving = At(id);
        var list = Layers(to);
        ImmutableList<ValueDriver> root;
        if (loc.Parent == to) {
            if (index > loc.Index) index--;
            if (index == loc.Index) return _model.Drivers;
            root = Replace(to, list.RemoveAt(loc.Index).Insert(index, moving));
        } else if (Nesting(to) > Nesting(loc.Parent)) {
            // Edit the deeper side first so cached ancestor indices stay valid.
            root = Replace(to, list.Insert(index, moving));
            root = Replace(loc.Parent, Layers(loc.Parent, root).RemoveAt(loc.Index), root);
        } else {
            root = Replace(loc.Parent, Layers(loc.Parent).RemoveAt(loc.Index));
            root = Replace(to, Layers(to, root).Insert(index, moving), root);
        }
        return root;
    }

    void Move(Guid id, Branch to, int index) {
        if (!CanMove(id, to)) return;
        var root = Moved(id, to, index);
        Reveal(to);
        SelectOnly(id);
        _model.Drivers = root;
    }

    bool TypeMismatch(ImmutableList<ValueDriver> root, DriverSlot slot) {
        bool invalid = false;
        DriverValueKind Visit(ImmutableList<ValueDriver> list, DriverValueKind input, DriverValueKind? expected) {
            foreach (var d in list) {
                if (d.Target != slot.Id || !d.Enabled) continue;
                if (Descriptor(d) is not { } desc) {
                    input = Infer(d, input);
                    continue;
                }
                if (desc.Bypass?.Invoke(d) == true) continue;
                var signature = desc.Signature(d);
                if (!signature.Input.Accepts(input)) { invalid = true; continue; }
                foreach (var p in desc.Parameters)
                    if (p.Drivable && d.Stacks.TryGetValue(p.StackId, out var values) && p.Visible?.Invoke(d) != false)
                        Visit(values, p.Default.Kind, p.Default.Kind);
                foreach (var s in desc.Stacks)
                    if (desc.TransparentStack != s.Id) Visit(d.Stack(s.Id), s.InputKind, s.OutputKind);
                input = desc.TransparentStack is { } key ? Visit(d.Stack(key), input, null) : signature.Output;
            }
            if (expected != null && input != expected) invalid = true;
            return input;
        }
        Visit(root, slot.Kind, slot.Kind);
        return invalid;
    }
}
