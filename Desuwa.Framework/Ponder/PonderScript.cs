using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Ponder;

/// <summary>Storyboard command builder for a single ponder section.</summary>
public sealed class PonderScript {
    readonly List<PonderStep> _steps = [];

    internal PonderScript() { }

    /// <summary>Immediately sets a model field value on both the sandbox stage and synced inspector.</summary>
    public PonderScript Set<TValue>(IDrivable target, ModelField<TValue> field, TValue value) => Set(target, field, value, null);

    /// <summary>Overrides the verb shown beside the focused field.</summary>
    public PonderScript Set<TValue>(IDrivable target, ModelField<TValue> field, TValue value, string? label) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(field);
        if (!field.IsWritable)
            throw new ArgumentException($"Field '{field.Id}' is not writable.", nameof(field));
        _steps.Add(new SetFieldStep(target, field, value, label));
        return this;
    }

    /// <summary>Smoothly interpolates a model field over <paramref name="duration"/> seconds.</summary>
    public PonderScript Animate<TValue>(
        IDrivable target,
        ModelField<TValue> field,
        TValue from,
        TValue to,
        double duration,
        PonderEasing easing = PonderEasing.CubicOut) => Animate(target, field, from, to, duration, null, easing);

    /// <summary>Overrides the action caption while retaining the field's units and value range.</summary>
    public PonderScript Animate<TValue>(IDrivable target, ModelField<TValue> field, TValue from, TValue to,
        double duration, string? label, PonderEasing easing = PonderEasing.CubicOut) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(field);
        if (!field.IsWritable)
            throw new ArgumentException($"Field '{field.Id}' is not writable.", nameof(field));
        if (!double.IsFinite(duration) || duration < 0)
            throw new ArgumentOutOfRangeException(nameof(duration), "Duration must be non-negative and finite.");
        _steps.Add(new AnimateFieldStep(
            target,
            field,
            duration,
            easing,
            t => field.WriteObject(target, PonderInterpolator.Lerp(from, to, t)), from, to, label));
        return this;
    }

    /// <summary>Mutates this build's lesson models synchronously. Replays, seeks and resuming after
    /// interaction reconstruct the scene and run earlier actions again. Keep actions deterministic
    /// and local to the lesson; do not perform external I/O or mutate shared state.</summary>
    public PonderScript Do(Action action) {
        ArgumentNullException.ThrowIfNull(action);
        _steps.Add(new ActionStep(action));
        return this;
    }

    /// <summary>Waits for <paramref name="seconds"/> before executing the next step.</summary>
    public PonderScript Idle(double seconds) {
        if (!double.IsFinite(seconds) || seconds < 0)
            throw new ArgumentOutOfRangeException(nameof(seconds), "Idle duration must be non-negative and finite.");
        if (seconds > 0)
            _steps.Add(new IdleStep(seconds));
        return this;
    }

    /// <summary>Runs all child steps declared inside <paramref name="build"/> concurrently and finishes when the longest finishes.</summary>
    public PonderScript Parallel(Action<PonderScript> build) {
        ArgumentNullException.ThrowIfNull(build);
        var child = new PonderScript();
        build(child);
        // Parallel children all start at t=0, including nested groups. Flatten once
        // so playback and seeking use exactly the same declaration order.
        var tracks = new List<PonderStep>(child._steps.Count);
        foreach (var step in child._steps) {
            if (step is AllowInteractionStep)
                throw new InvalidOperationException("An interaction must be a sequential step, outside Parallel().");
            if (step is ParallelStep nested) tracks.AddRange(nested.Tracks);
            else tracks.Add(step);
        }
        if (tracks.Count > 0) _steps.Add(new ParallelStep(tracks));
        return this;
    }

    /// <summary>Switches the synced inspector pane to display <paramref name="target"/>.</summary>
    public PonderScript Inspect(IDrivable target, string? title = null) {
        ArgumentNullException.ThrowIfNull(target);
        _steps.Add(new InspectTargetStep(target, title));
        return this;
    }

    /// <summary>Highlights <paramref name="element"/> inside the ponder stage.</summary>
    public PonderScript FocusElement(Element element) {
        ArgumentNullException.ThrowIfNull(element);
        _steps.Add(new FocusElementStep(element));
        return this;
    }

    /// <summary>Clears any active stage element highlight.</summary>
    public PonderScript ClearElementFocus() {
        _steps.Add(new FocusElementStep(null));
        return this;
    }

    /// <summary>Highlights the matching <see cref="Editing.FieldHost"/> row in the synced inspector and scrolls it into view.</summary>
    public PonderScript FocusField(IDrivable target, ModelField field) => FocusField(target, field, null);

    /// <summary>Supply a short localized prompt while this field is editable during an exercise.</summary>
    public PonderScript FocusField(IDrivable target, ModelField field, string? prompt) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(field);
        _steps.Add(new FocusFieldStep(target, field.Id, prompt));
        return this;
    }

    /// <summary>Clears any active inspector field highlight.</summary>
    public PonderScript ClearFieldFocus() {
        _steps.Add(new FocusFieldStep(null, null));
        return this;
    }

    /// <summary>Clears both stage element and inspector field highlights.</summary>
    public PonderScript ClearFocus() {
        _steps.Add(new FocusElementStep(null));
        _steps.Add(new FocusFieldStep(null, null));
        _steps.Add(new AnchorFocusStep(null));
        return this;
    }

    /// <summary>Shows a Fluent callout bubble in the ponder stage.</summary>
    public PonderScript ShowTip(string title, string body, Element? anchor = null, PonderTipPlacement placement = PonderTipPlacement.Auto) {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        _steps.Add(new ShowTipStep(title, body, anchor, placement));
        return this;
    }

    /// <summary>Hides the current callout bubble.</summary>
    public PonderScript HideTip() {
        _steps.Add(new HideTipStep());
        return this;
    }

    /// <summary>Show native handles without forwarding clicks to the wallpaper. Enable input separately via Gizmos.</summary>
    public PonderScript ShowGizmos(IDrivable target, bool outline = false, bool allowSelection = false) {
        ArgumentNullException.ThrowIfNull(target);
        _steps.Add(new NativeHandlesStep(target, outline, allowSelection));
        return this;
    }

    public PonderScript HideGizmos() {
        _steps.Add(new NativeHandlesStep(null, false, false));
        return this;
    }

    public PonderScript Show(PonderFixture fixture, PonderDock dock = PonderDock.Right) {
        ArgumentNullException.ThrowIfNull(fixture);
        _steps.Add(new FixtureStep(fixture, dock));
        return this;
    }

    public PonderScript Hide(PonderFixture fixture) {
        ArgumentNullException.ThrowIfNull(fixture);
        _steps.Add(new FixtureStep(fixture, null));
        return this;
    }

    public PonderScript Show(PonderGuide guide) => Guide(guide, true);
    public PonderScript Hide(PonderGuide guide) => Guide(guide, false);

    PonderScript Guide(PonderGuide guide, bool visible) {
        ArgumentNullException.ThrowIfNull(guide);
        _steps.Add(new GuideStep(guide, visible));
        return this;
    }

    /// <summary>Focus a control by stable key, or a point of interest on an element or guide.</summary>
    public PonderScript Focus(PonderAnchor? anchor) => Focus(anchor, null);

    /// <summary>Keep a short action prompt on a tool, guide or stage anchor until focus changes.</summary>
    public PonderScript Focus(PonderAnchor? anchor, string? label) {
        _steps.Add(new AnchorFocusStep(anchor, label));
        return this;
    }

    /// <summary>Follow a moving target in the rendered stage, including tools and guide handles.</summary>
    public PonderScript MovePointer(PonderAnchor anchor, double duration = .45, PonderEasing easing = PonderEasing.CubicInOut) {
        ArgumentNullException.ThrowIfNull(anchor);
        if (!double.IsFinite(duration) || duration < 0) throw new ArgumentOutOfRangeException(nameof(duration));
        _steps.Add(new AnchorPointerStep(anchor, duration, easing));
        return this;
    }

    /// <summary>Moves a simulated pointer across the stage in normalized [0..1] coordinates.</summary>
    public PonderScript MovePointer(Point normalizedPosition, double duration = 0.45, PonderEasing easing = PonderEasing.CubicInOut) {
        if (!double.IsFinite(normalizedPosition.X) || !double.IsFinite(normalizedPosition.Y))
            throw new ArgumentOutOfRangeException(nameof(normalizedPosition), "Pointer coordinates must be finite.");
        if (!double.IsFinite(duration) || duration < 0)
            throw new ArgumentOutOfRangeException(nameof(duration), "Duration must be non-negative and finite.");
        var clamped = new Point(Math.Clamp(normalizedPosition.X, 0, 1), Math.Clamp(normalizedPosition.Y, 0, 1));
        _steps.Add(new MovePointerStep(clamped, duration, easing));
        return this;
    }

    /// <summary>Hides the simulated pointer and sends a pointer-leave update to the stage.</summary>
    public PonderScript LeavePointer() {
        _steps.Add(new LeavePointerStep());
        return this;
    }

    /// <summary>
    /// Temporarily hands control to the user for <paramref name="duration"/> seconds.
    /// Subsequent steps restore the scripted state. The final exercise keeps the learner's edits for exploration.
    /// </summary>
    public PonderScript AllowInteraction(
        double duration,
        string hint,
        PonderInteractionScope scope = PonderInteractionScope.StageAndInspector) {
        if (!double.IsFinite(duration) || duration <= 0)
            throw new ArgumentOutOfRangeException(nameof(duration), "Interaction duration must be positive and finite.");
        ArgumentException.ThrowIfNullOrWhiteSpace(hint);
        if (scope == PonderInteractionScope.None)
            throw new ArgumentException("Interaction scope must enable stage, inspector, or both.", nameof(scope));
        _steps.Add(new AllowInteractionStep(duration, hint, scope));
        return this;
    }

    /// <summary>Waits without a timeout for a pure test of the lesson state. Checked on idle ticks
    /// after the user releases the pointer. The learner can always skip. A successful final
    /// exercise retains the learner's changes; subsequent scripted steps rebuild the example.</summary>
    public PonderScript AllowInteractionUntil(Func<bool> completed, string hint,
        PonderInteractionScope scope = PonderInteractionScope.StageAndInspector) {
        ArgumentNullException.ThrowIfNull(completed);
        ArgumentException.ThrowIfNullOrWhiteSpace(hint);
        if (scope == PonderInteractionScope.None) throw new ArgumentOutOfRangeException(nameof(scope));
        _steps.Add(new AllowInteractionStep(0, hint, scope, completed));
        return this;
    }

    internal IReadOnlyList<PonderStep> BuildSteps() => _steps.ToArray();
}

internal abstract record PonderStep(double Duration) {
    internal static double MeasureDuration(IReadOnlyList<PonderStep> steps) {
        double total = 0;
        for (int i = 0; i < steps.Count; i++)
            total += steps[i].Duration;
        return total;
    }
}

internal sealed record SetFieldStep(IDrivable Target, ModelField Field, object? Value, string? Label) : PonderStep(0);
internal sealed record AnimateFieldStep(IDrivable Target, ModelField Field, double Duration, PonderEasing Easing,
    Action<double> Apply, object? From, object? To, string? Label) : PonderStep(Duration);
internal sealed record ActionStep(Action Action) : PonderStep(0);
internal sealed record IdleStep(double Duration) : PonderStep(Duration);
internal sealed record ParallelStep(IReadOnlyList<PonderStep> Tracks) : PonderStep(Tracks.Count == 0 ? 0 : Tracks.Max(static s => s.Duration));
internal sealed record InspectTargetStep(IDrivable Target, string? Title) : PonderStep(0);
internal sealed record FocusElementStep(Element? Element) : PonderStep(0);
internal sealed record FocusFieldStep(IDrivable? Target, string? FieldId, string? Prompt = null) : PonderStep(0);
internal sealed record ShowTipStep(string Title, string Body, Element? Anchor, PonderTipPlacement Placement) : PonderStep(0);
internal sealed record HideTipStep() : PonderStep(0);
internal sealed record MovePointerStep(Point TargetNormalized, double Duration, PonderEasing Easing) : PonderStep(Duration);
internal sealed record LeavePointerStep() : PonderStep(0);
internal sealed record NativeHandlesStep(IDrivable? Target, bool Outline, bool AllowSelection) : PonderStep(0);
internal sealed record FixtureStep(PonderFixture Fixture, PonderDock? Dock) : PonderStep(0);
internal sealed record GuideStep(PonderGuide Guide, bool Visible) : PonderStep(0);
internal sealed record AnchorFocusStep(PonderAnchor? Anchor, string? Label = null) : PonderStep(0);
internal sealed record AnchorPointerStep(PonderAnchor Anchor, double Duration, PonderEasing Easing) : PonderStep(Duration);
internal sealed record AllowInteractionStep(double Duration, string Hint, PonderInteractionScope Scope, Func<bool>? Completed = null) : PonderStep(Duration);

internal static class PonderInterpolator {
    public static TValue Lerp<TValue>(TValue from, TValue to, double t) {
        t = Math.Clamp(t, 0, 1);
        if (t <= 0) return from;
        if (t >= 1) return to;

        if (typeof(TValue) == typeof(double)) {
            double a = (double)(object)from!;
            double b = (double)(object)to!;
            return (TValue)(object)(a + (b - a) * t);
        }
        if (typeof(TValue) == typeof(float)) {
            float a = (float)(object)from!;
            float b = (float)(object)to!;
            return (TValue)(object)(float)(a + (b - a) * t);
        }
        if (typeof(TValue) == typeof(int)) {
            int a = (int)(object)from!;
            int b = (int)(object)to!;
            return (TValue)(object)(int)Math.Round(a + (b - a) * t);
        }
        if (typeof(TValue) == typeof(Color)) {
            var a = (Color)(object)from!;
            var b = (Color)(object)to!;
            return (TValue)(object)Color.FromArgb(
                LerpByte(a.A, b.A, t),
                LerpByte(a.R, b.R, t),
                LerpByte(a.G, b.G, t),
                LerpByte(a.B, b.B, t));
        }
        if (typeof(TValue) == typeof(Point)) {
            var a = (Point)(object)from!;
            var b = (Point)(object)to!;
            return (TValue)(object)new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        }
        if (typeof(TValue) == typeof(Vector)) {
            var a = (Vector)(object)from!;
            var b = (Vector)(object)to!;
            return (TValue)(object)new Vector(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        }
        if (typeof(TValue) == typeof(Size)) {
            var a = (Size)(object)from!;
            var b = (Size)(object)to!;
            return (TValue)(object)new Size(a.Width + (b.Width - a.Width) * t, a.Height + (b.Height - a.Height) * t);
        }
        if (typeof(TValue) == typeof(Thickness)) {
            var a = (Thickness)(object)from!;
            var b = (Thickness)(object)to!;
            return (TValue)(object)new Thickness(
                a.Left + (b.Left - a.Left) * t,
                a.Top + (b.Top - a.Top) * t,
                a.Right + (b.Right - a.Right) * t,
                a.Bottom + (b.Bottom - a.Bottom) * t);
        }

        return t >= 0.5 ? to : from;
    }

    static byte LerpByte(byte a, byte b, double t) =>
        (byte)Math.Clamp(Math.Round(a + (b - a) * t), 0, 255);
}
