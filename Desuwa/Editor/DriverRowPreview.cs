using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;

namespace Desuwa.Editor;

// The tree's sampler owns the clock. Drawing never instantiates or wakes a source.
internal sealed class DriverRowPreview : Control {
    internal bool CanReuse(Driver d) => d.SourceId == _operation.SourceId;
    const int Capacity = 32;
    readonly DriverPreview _draw;
    readonly IBrush _fallback;
    readonly Pen _pen;
    readonly DriverValue[] _history = new DriverValue[Capacity * 2];
    int _count, _head;
    Driver _operation;

    internal DriverRowPreview(DriverPreview draw, Driver operation, IBrush brush) {
        _draw = draw;
        _operation = operation;
        _fallback = brush;
        _pen = new Pen(brush, 1.6);
        ActualThemeVariantChanged += (_, _) => UpdateBrush();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        UpdateBrush();
    }

    void UpdateBrush() {
        var resolved = this.TryFindResource("AccentTextFillColorPrimaryBrush", ActualThemeVariant, out var r) && r is IBrush b
            ? b : _fallback;
        _pen.Brush = resolved;
        InvalidateVisual();
    }

    internal void Sample(Driver d, DriverValue? output) {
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
            _draw(context, rect, _pen, _operation, _history.AsSpan(_head + Capacity - _count, _count));
    }
}

internal sealed partial class DriverSlotButton {
    readonly Dictionary<Guid, Control> _summaries = [];
    readonly Dictionary<Guid, Control> _previousPreviews = [];
    readonly Dictionary<Guid, string> _overridden = [];
    readonly HashSet<Guid> _issueNodes = [];
    readonly HashSet<Branch> _issueBranches = [];

    void UpdateRowSummary(Driver d) {
        if (_summaries.GetValueOrDefault(d.Id) is TextBlock text)
            text.Text = Descriptor(d)?.Summary?.Invoke(d);
    }

    // Only a later operation that explicitly ignores its input cuts the data flow.
    // Branches and parameter stacks have their own accumulators. Transparent stacks do not.
    void FindOverrides() {
        _overridden.Clear();
        string? Visit(Branch branch, string? by) {
            var items = Layers(branch);
            for (int i = items.Count - 1; i >= 0; i--) {
                var d = items[i];
                if (!d.IsEnabled) continue;
                var desc = Descriptor(d);
                if (desc?.Bypass?.Invoke(d) == true || desc == null && Variable(d) == null) continue;
                if (by != null) _overridden[d.Id] = by;
                if (desc?.TransparentStack is { } key) {
                    by = Visit(new(d.Id, key), by);
                    continue;
                }
                if (desc == null || !desc.Signature(d).Input.ReadsInput) by = Describe(d);
                foreach (var (name, _) in d.Stacks) Visit(new(d.Id, name), null);
            }
            return by;
        }
        Visit(default, null);
    }

    void FindIssues(DriverSlot slot) {
        _issueNodes.Clear();
        _issueBranches.Clear();
        (DriverValueKind Output, bool HasIssue) Visit(ImmutableList<Driver> list, DriverValueKind input, DriverValueKind? expected) {
            bool branchIssue = false;
            foreach (var d in list) {
                bool nodeIssue = Missing(d);
                if (!d.IsEnabled) {
                    if (nodeIssue) {
                        _issueNodes.Add(d.Id);
                        branchIssue = true;
                    }
                    continue;
                }
                if (Descriptor(d) is not { } desc) {
                    input = Infer(d, input);
                    if (nodeIssue) {
                        _issueNodes.Add(d.Id);
                        branchIssue = true;
                    }
                    continue;
                }
                if (desc.Bypass?.Invoke(d) == true) {
                    if (nodeIssue) {
                        _issueNodes.Add(d.Id);
                        branchIssue = true;
                    }
                    continue;
                }
                var signature = desc.Signature(d);
                if (!signature.Input.Accepts(input)) {
                    _issueNodes.Add(d.Id);
                    branchIssue = true;
                    continue;
                }
                foreach (var p in d.GetFields()) {
                    if (p.Drivable && p.SignalKind is { } pk && d.Stack(p.Id) is { Count: > 0 } values && p.Active?.Invoke(d) != false) {
                        var (_, childIssue) = Visit(values, pk, pk);
                        if (childIssue) {
                            _issueBranches.Add(new(d.Id, p.Id));
                            nodeIssue = true;
                        }
                    }
                }
                foreach (var s in desc.Stacks) {
                    if (desc.TransparentStack == s.Id) continue;
                    var (_, childIssue) = Visit(d.Stack(s.Id), s.InputKind, s.OutputKind);
                    if (childIssue) {
                        _issueBranches.Add(new(d.Id, s.Id));
                        nodeIssue = true;
                    }
                }
                if (desc.TransparentStack is { } key) {
                    var (transparentOut, childIssue) = Visit(d.Stack(key), input, null);
                    input = transparentOut;
                    if (childIssue) {
                        _issueBranches.Add(new(d.Id, key));
                        nodeIssue = true;
                    }
                } else {
                    input = signature.Output;
                }
                if (nodeIssue) {
                    _issueNodes.Add(d.Id);
                    branchIssue = true;
                }
            }
            if (expected != null && input != expected)
                branchIssue = true;
            return (input, branchIssue);
        }
        Visit(_model.Drivers.Get(slot.Id), slot.Kind, slot.Kind);
    }

    string TypeBadge(Driver d, Location location) {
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
