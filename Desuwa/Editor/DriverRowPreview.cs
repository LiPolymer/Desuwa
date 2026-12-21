using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;

namespace Desuwa.Editor;

// The tree's sampler owns the clock. Drawing never instantiates or wakes a source.
internal sealed class DriverRowPreview(DriverPreview draw, ValueDriver operation, IBrush brush) : Control {
    internal bool CanReuse(ValueDriver d) => d.SourceId == _operation.SourceId;
    const int Capacity = 32;
    readonly Pen _pen = new(brush, 1.6);
    readonly DriverValue[] _history = new DriverValue[Capacity * 2];
    int _count, _head;
    ValueDriver _operation = operation;

    internal void Sample(ValueDriver d, DriverValue? output) {
        if (!IsVisible || output == null) {
            if (_count == 0) return;
            _count = _head = 0;
        } else {
            _operation = d;
            _history[_head] = _history[_head + Capacity] = output.Value;
            _head = (_head + 1) % Capacity;
            if (_count < Capacity) _count++;
        }
        InvalidateVisual();
    }

    public override void Render(DrawingContext context) {
        if (_count == 0) return;
        var rect = new Rect(Bounds.Size);
        using (context.PushClip(rect))
            draw(context, rect, _pen, _operation, _history.AsSpan(_head + Capacity - _count, _count));
    }
}

internal sealed partial class DriverSlotButton {
    readonly Dictionary<Guid, Control> _summaries = [];
    readonly Dictionary<Guid, DriverRowPreview> _previousPreviews = [];
    readonly Dictionary<Guid, string> _overridden = [];

    void UpdateRowSummary(ValueDriver d) {
        if (_summaries.GetValueOrDefault(d.Id) is TextBlock text)
            text.Text = Descriptor(d)?.Summary?.Invoke(d);
    }

    // Only a later operation that explicitly ignores its input cuts the data flow.
    // Branches and parameter stacks have their own accumulators. Transparent stacks do not.
    void FindOverrides(DriverSlot slot) {
        _overridden.Clear();
        string? Visit(Branch branch, string? by) {
            var items = Layers(branch);
            for (int i = items.Count - 1; i >= 0; i--) {
                var d = items[i];
                if (d.Target != slot.Id || !d.Enabled) continue;
                var desc = Descriptor(d);
                if (desc?.Bypass?.Invoke(d) == true || desc == null && Variable(d) == null) continue;
                if (by != null) _overridden[d.Id] = by;
                if (desc?.TransparentStack is { } key) {
                    by = Visit(new(d.Id, key), by);
                    continue;
                }
                if (desc == null || !desc.Signature(d).Input.ReadsInput) by = Describe(d);
                foreach (var name in d.Stacks.Keys) Visit(new(d.Id, name), null);
            }
            return by;
        }
        Visit(default, null);
    }

    string TypeBadge(ValueDriver d, Location location) {
        var desc = Descriptor(d);
        var signature = desc?.Signature(d);
        var input = signature?.Input ?? DriverInput.None;
        var output = desc?.TransparentStack != null ? Infer(d, location.Input) :
            signature?.Output ?? Variable(d)?.Kind ?? location.Input;
        var label = DriverMath.KindLabel(output);
        if (input.Kind is { } expected && expected != location.Input)
            return $"需要{DriverMath.KindLabel(expected)}输入";
        return input.ReadsInput && location.Input != output ? $"{DriverMath.KindLabel(location.Input)} → {label}" : label;
    }
}
