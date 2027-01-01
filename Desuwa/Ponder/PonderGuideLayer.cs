using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Rendering;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Ponder;

namespace Desuwa.Ponder;

internal sealed class PonderGuideLayer : Control, ICustomHitTest {
    IReadOnlyList<PonderGuide> _guides = [];
    Func<PonderAnchor, Point?> _resolve = static _ => null;
    double _seconds;
    double _visualSeconds;
    bool _snap = true;
    Dictionary<PonderGuide, double> _starts = new(ReferenceEqualityComparer.Instance);
    Dictionary<PonderGuide, double> _previous = new(ReferenceEqualityComparer.Instance);
    readonly List<(PonderGuide Guide, string Key)> _resolving = [];
    PonderGuideTheme _theme = null!;
    PonderGuide? _active;
    IPointer? _pointer;
    IGizmoGesture? _gesture;
    TopLevel? _keyboardRoot;

    public PonderGuideLayer() {
        IsHitTestVisible = false;
        RefreshTheme();
        ActualThemeVariantChanged += (_, _) => RefreshTheme();
    }

    public bool IsDragging => _gesture != null;

    internal void Advance(double seconds, bool snap) {
        _visualSeconds = seconds;
        _snap = snap || !Motion.Enabled;
    }

    public void Update(IReadOnlyList<PonderGuide> guides, Func<PonderAnchor, Point?> resolve, double seconds, bool interactive) {
        _guides = guides;
        _resolve = resolve;
        _seconds = seconds;
        if (_active != null && (!interactive || !ContainsGuide(_active)))
            Cancel();
        IsHitTestVisible = interactive && guides.Count != 0;
        if (guides.Count == 0 && _starts.Count == 0)
            return;

        // The runner mutates its guide list in place. Retain only uninterrupted appearances.
        (_previous, _starts) = (_starts, _previous);
        for (int i = 0; i < guides.Count; i++) {
            var guide = guides[i];
            _starts[guide] = _snap ? double.NegativeInfinity : _previous.GetValueOrDefault(guide, _visualSeconds);
        }
        _previous.Clear();
        InvalidateVisual();
    }

    public void Clear() {
        Advance(0, true);
        Update([], static _ => null, 0, false);
    }

    bool ContainsGuide(PonderGuide guide) {
        for (int i = 0; i < _guides.Count; i++)
            if (ReferenceEquals(_guides[i], guide))
                return true;
        return false;
    }

    public Point? Anchor(PonderGuide guide, string key) {
        if (!ContainsGuide(guide))
            return null;
        // A guide can resolve another guide's anchor. Cycles have no position.
        foreach (var entry in _resolving)
            if (ReferenceEquals(entry.Guide, guide) && entry.Key == key)
                return null;
        _resolving.Add((guide, key));
        try {
            return guide.Anchor(Context(), key);
        } finally {
            _resolving.RemoveAt(_resolving.Count - 1);
        }
    }

    PonderGuideContext Context() => new(_resolve, _seconds, Bounds.Size, _theme, null);

    void RefreshTheme() {
        IBrush Brush(string key, IBrush fallback) =>
            this.TryFindResource(key, ActualThemeVariant, out var resource) && resource is IBrush brush ? brush : fallback;
        _theme = new PonderGuideTheme(Brush("AccentFillColorDefaultBrush", Brushes.DodgerBlue),
            Brush("TextFillColorPrimaryBrush", Brushes.Black), Brush("SolidBackgroundFillColorTertiaryBrush", Brushes.White));
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        RefreshTheme();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        Clear();
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context) {
        bool animate = !_snap && Motion.Enabled;
        double pulse = animate ? Math.Sin(_visualSeconds * Math.Tau / 2) * 0.08 : 0;
        for (int i = 0; i < _guides.Count; i++) {
            var guide = _guides[i];
            double progress = 1;
            if (animate && _starts.TryGetValue(guide, out double start)) {
                double t = (_visualSeconds - start) * 1000 / (int)MotionDuration.Slow;
                if (t < 1)
                    progress = Motion.Ease(Math.Max(0, t), MotionEase.Enter);
            }
            guide.Render(new PonderGuideContext(_resolve, _seconds, Bounds.Size, _theme, context, progress, 1 + pulse));
        }
    }

    PonderGuide? HandleAt(Point position) {
        if (!IsHitTestVisible || IsDragging)
            return null;
        var frame = Context();
        for (int i = _guides.Count - 1; i >= 0; i--)
            if (_guides[i].HitTest(frame, position))
                return _guides[i];
        return null;
    }

    bool ICustomHitTest.HitTest(Point point) => HandleAt(point) != null;

    GizmoPointer Pointer(PointerEventArgs e) => new(e.GetPosition(this), e.KeyModifiers);

    protected override void OnPointerPressed(PointerPressedEventArgs e) {
        base.OnPointerPressed(e);
        if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        var pointer = Pointer(e);
        if (HandleAt(pointer.Position) is not { } guide || guide.BeginGesture(Context(), pointer) is not { } gesture)
            return;
        e.Handled = true;
        _active = guide;
        _gesture = gesture;
        _pointer = e.Pointer;
        _keyboardRoot = TopLevel.GetTopLevel(this);
        _keyboardRoot?.AddHandler(KeyDownEvent, OnDragKeyDown, RoutingStrategies.Tunnel);
        e.Pointer.Capture(this);
        if (e.Pointer.Captured != this)
            Cancel();
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        if (_pointer != e.Pointer || _gesture == null)
            return;
        e.Handled = true;
        _gesture.Update(Pointer(e));
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        if (_pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left)
            return;
        e.Handled = true;
        var pointer = Pointer(e);
        EndGesture()?.Complete(pointer);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) {
        base.OnPointerCaptureLost(e);
        if (_pointer == e.Pointer)
            Cancel();
    }

    void OnDragKeyDown(object? sender, KeyEventArgs e) {
        if (e.Key != Key.Escape)
            return;
        e.Handled = true;
        Cancel();
    }

    public void Cancel() => EndGesture()?.Cancel();

    IGizmoGesture? EndGesture() {
        if (_gesture is not { } gesture)
            return null;
        // Releasing capture can synchronously raise PointerCaptureLost.
        var pointer = _pointer;
        _gesture = null;
        _pointer = null;
        _active = null;
        _keyboardRoot?.RemoveHandler(KeyDownEvent, OnDragKeyDown);
        _keyboardRoot = null;
        if (pointer?.Captured == this)
            pointer.Capture(null);
        InvalidateVisual();
        return gesture;
    }
}
