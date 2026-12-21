using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Avalonia.Controls;
using Desuwa.Framework.Driving;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton {
    readonly List<(Guid Id, DriverStackSlot Slot)> _path = [];
    DriverStackSlot? CurrentStack => _path.Count == 0 ? null : _path[^1].Slot;
    DriverSourceDescriptor? Descriptor(ValueDriver d) => _surface.Registry.FindDriverSource(d.SourceId);
    IEnumerable<DriverSourceDescriptor> Available => _surface.Registry.DriverSources.Values.Select(f => f.Descriptor)
        .Where(d => _allowHostSources || d.Scope != DriverSourceScope.Host);

    ImmutableList<ValueDriver> Layers(bool inStack) {
        var list = _model.Drivers;
        if (!inStack) return list;
        for (int i = 0; i < _path.Count; i++) {
            var parent = list.Find(d => d.Id == _path[i].Id);
            if (parent == null || Descriptor(parent)?.Stacks.Contains(_path[i].Slot) != true) {
                _path.RemoveRange(i, _path.Count - i);
                break;
            }
            list = parent.Stack(_path[i].Slot.Id);
        }
        return list;
    }

    void SetLayers(ImmutableList<ValueDriver> next, bool inStack) {
        ImmutableList<ValueDriver> Replace(ImmutableList<ValueDriver> list, int depth) {
            if (!inStack || depth == _path.Count) return next;
            var (id, slot) = _path[depth];
            var index = list.FindIndex(d => d.Id == id);
            var parent = list[index];
            return list.SetItem(index, parent.WithStack(slot.Id, Replace(parent.Stack(slot.Id), depth + 1)));
        }
        _model.Drivers = Replace(_model.Drivers, 0);
    }

    void EnterStack(Guid id, DriverStackSlot stack) {
        _path.Add((id, stack));
        _expanded = 0;
        _stack!.Viewport.Offset = default;
        RefreshStack();
    }

    void Up() {
        var id = _path[^1].Id;
        _path.RemoveAt(_path.Count - 1);
        _expanded = Layers(true).FindIndex(d => d.Id == id);
        RefreshStack();
    }

    static int Depth(ValueDriver d) => 1 + d.Stacks.Values.SelectMany(s => s).Select(Depth).DefaultIfEmpty().Max();
    bool Room(int count) => CurrentStack?.MaxCount is not { } max || count <= max;
    DriverValueKind? OutputOf(ValueDriver d) => d.SourceId == DriverSources.Variable ? Variable(d)?.Kind : Descriptor(d)?.OutputKind;
    DriverValueKind InputAt(DriverSlot slot, int index, bool inStack) {
        var list = Layers(inStack);
        var kind = inStack ? CurrentStack?.InputKind ?? slot.Kind : slot.Kind;
        for (int i = 0; i < list.Count && (index < 0 || i < index); i++) {
            var d = list[i];
            if (d.Target != slot.Id || !d.Enabled || Descriptor(d)?.Bypass?.Invoke(d) == true) continue;
            kind = OutputOf(d) ?? kind;
        }
        return kind;
    }

    ValueDriver? InlineChild(ValueDriver driver) {
        if (Descriptor(driver)?.Stacks is not { Length: 1 } slots || !slots[0].InlineSingleChild) return null;
        var children = driver.Stack(slots[0].Id);
        return children.Count == 1 && children[0].Enabled && Descriptor(children[0]) is not { Stacks.Length: > 0 } ? children[0] : null;
    }

    IEnumerable<(DriverSourceDescriptor Parent, DriverStackSlot Slot)> Wrappers(DriverValueKind input, DriverValueKind output) {
        foreach (var d in Available) {
            if (d.InputKind != null && d.InputKind != input || d.OutputKind != output) continue;
            foreach (var s in d.Stacks)
                if (s.AllowRangeWrapping && s.InputKind == input && s.OutputKind == output) yield return (d, s);
        }
    }

    void SelectRange(DriverSlot slot, int start = -1) {
        var window = _stack!;
        var panel = window.Layers;
        panel.Children.Clear();
        window.Viewport.Offset = default;
        panel.Children.Add(ActionRow(FluentGlyph.ChevronLeft, start < 0 ? "选择起始层" : "选择结束层", () => {
            if (start < 0) RefreshStack(); else SelectRange(slot);
        }));
        var layers = Layers(true);
        var indices = Indices(slot, true).ToList();
        for (int pos = 0; pos < indices.Count; pos++) {
            int i = indices[pos];
            if (i < start) continue;
            var label = $"{pos + 1} · {Describe(layers[i])}";
            if (start < 0) {
                panel.Children.Add(ActionRow(SourceGlyph(layers[i].SourceId), label, () => SelectRange(slot, i), trailingIcon: FluentGlyph.ChevronRight));
                continue;
            }
            var children = layers.GetRange(start, i - start + 1).FindAll(d => d.Target == slot.Id);
            var wrappers = Wrappers(InputAt(slot, start, true), InputAt(slot, i + 1, true))
                .Where(w => w.Slot.MaxCount == null || children.Count <= w.Slot.MaxCount).ToList();
            void Wrap((DriverSourceDescriptor Parent, DriverStackSlot Slot) wrap) {
                var parent = new ValueDriver(slot.Id, wrap.Parent.Id);
                parent = (wrap.Parent.Initialize?.Invoke(slot, parent) ?? parent).WithStack(wrap.Slot.Id, children);
                var next = layers.ToBuilder();
                for (int j = i; j >= start; j--)
                    if (layers[j].Target == slot.Id) next.RemoveAt(j);
                next.Insert(start, parent);
                _expanded = start;
                SetLayers(next.ToImmutable(), true);
            }
            var end = ActionRow(SourceGlyph(layers[i].SourceId), label, () => {
                if (wrappers.Count == 1) { Wrap(wrappers[0]); return; }
                panel.Children.Clear();
                panel.Children.Add(ActionRow(FluentGlyph.ChevronLeft, "选择容器", () => SelectRange(slot, start)));
                foreach (var w in wrappers)
                    panel.Children.Add(ActionButton($"{w.Parent.Label} · {w.Slot.Label}", () => Wrap(w)));
            }, trailing: $"{children.Count} 层");
            end.IsEnabled = wrappers.Count != 0 && _path.Count + children.Max(Depth) + 1 <= DriverTree.MaxDepth;
            panel.Children.Add(end);
        }
    }

    bool CanUngroup(ValueDriver d, DriverStackSlot stack) => d.Enabled && stack.CanUnwrap?.Invoke(d) == true &&
        Room(Layers(true).Count - 1 + d.Stack(stack.Id).Count);

    Button? StackControls(StackPanel body, int index, ValueDriver driver) {
        if (Descriptor(driver) is not { } descriptor) return null;
        Button? unwrap = null;
        foreach (var s in descriptor.Stacks) {
            var enter = ActionRow(FluentGlyph.Layer, s.Label, () => EnterStack(driver.Id, s),
                trailing: $"{driver.Stack(s.Id).Count} 层", trailingIcon: FluentGlyph.ChevronRight);
            if (descriptor.Stacks.Length != 1 || s.CanUnwrap == null) {
                body.Children.Add(enter);
                continue;
            }
            unwrap = ActionButton("解组", () => {
                var layers = Layers(true);
                var live = layers[index];
                if (CanUngroup(live, s)) SetLayers(layers.RemoveAt(index).InsertRange(index, live.Stack(s.Id)), true);
            }, "仅在不改变输出时可解组");
            unwrap.IsEnabled = CanUngroup(driver, s);
            body.Children.Add(Row(enter, unwrap));
        }
        return unwrap;
    }
}
