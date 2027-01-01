using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Desuwa.Framework.Editing;

/// <summary>Visual feedback for a drop decision already made by the host.</summary>
public enum DropVerdict { Allowed, Warning, Rejected }

/// <summary>Non-interactive overlay for insertion, drop and focus cues. Place last
/// in a Grid and supply local DIP coordinates. The caller owns the actual hit test.</summary>
public sealed class TargetIndicator : Control {
    enum Kind { None, Insert, Receive, Highlight, Selected, Spotlight, Scope }

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<TargetIndicator, IBrush?>(nameof(Stroke));
    public IBrush? Stroke => GetValue(StrokeProperty);
    static TargetIndicator() => AffectsRender<TargetIndicator>(StrokeProperty);

    Pen? _pen;
    IDisposable? _color;
    DropVerdict _verdict;
    Kind _kind;
    MotionTrack? _reveal;
    double _progress = 1;
    Rect _box;
    object? _target;
    Rect? _from;
    double _start;

    public TargetIndicator() {
        IsHitTestVisible = false;
        IsVisible = false;
    }

    /// <summary>Remove feedback immediately on release, cancellation or loss of the target.</summary>
    public void Clear() {
        if (_kind == Kind.None) return;
        _reveal?.Cancel();
        _kind = Kind.None;
        _target = null;
        IsVisible = false;
    }

    void SetColor(DropVerdict verdict) {
        if (_color != null && _verdict == verdict) return;
        _verdict = verdict;
        _color?.Dispose();
        _color = this.Bind(StrokeProperty, this.GetResourceObservable(verdict switch {
            DropVerdict.Rejected => "SystemFillColorCriticalBrush",
            DropVerdict.Warning => "SystemFillColorCautionBrush",
            _ => "AccentFillColorDefaultBrush"
        }));
    }

    public void Insert(double x, double y, double width, DropVerdict verdict = DropVerdict.Allowed) =>
        ShowTarget(Kind.Insert, new Rect(x, y, width, 0), verdict);

    /// <summary>Omit bounds to outline the entire host, including after a resize.</summary>
    public void Receive(Rect? bounds = null, DropVerdict verdict = DropVerdict.Allowed) =>
        ShowTarget(Kind.Receive, bounds ?? default, verdict);

    public void Highlight(Rect bounds) => ShowTarget(Kind.Highlight, bounds, DropVerdict.Allowed);

    public void Select(bool selected) {
        if (selected) ShowTarget(Kind.Selected, default, DropVerdict.Allowed);
        else Clear();
    }

    // A drop must always read at its exact landing point, even during fast reversals.
    // Animate the pin and its halo, never the location or the verdict.
    void ShowTarget(Kind kind, Rect box, DropVerdict verdict) {
        if (_kind == kind && _box == box && _verdict == verdict) return;
        bool restart = _kind != kind || _verdict != verdict || Math.Abs(_box.Y - box.Y) > 4;
        _kind = kind;
        _target = null;
        _box = box;
        SetColor(verdict);
        IsVisible = true;
        if (restart && Motion.Enabled) {
            _reveal ??= new MotionTrack(this, SetProgress);
            _reveal.Snap(0);
            _reveal.To(1, kind == Kind.Highlight ? MotionDuration.Slow : MotionDuration.Normal, MotionEase.Linear);
        } else if (!Motion.Enabled) {
            _progress = 1;
        }
        InvalidateVisual();
    }

    void SetProgress(double value) {
        _progress = value;
        InvalidateVisual();
    }

    // Sample teaching cues on the lesson clock, including pauses and seeks. Only
    // morph between different subjects. A moving subject stays under its outline.
    public bool Moving => _progress < 1 && _kind is Kind.Spotlight or Kind.Scope;

    /// <summary>Sample on a presentation clock. Returns the visible rectangle for aligned masks.</summary>
    public Rect Spotlight(object target, Rect bounds, double seconds, bool snap = false) =>
        Sample(Kind.Spotlight, target, bounds, seconds, snap);

    public void Scope(bool active, double seconds, bool snap = false) {
        if (!active) Clear();
        else Sample(Kind.Scope, this, new Rect(Bounds.Size), seconds, snap);
    }

    Rect Sample(Kind kind, object target, Rect bounds, double seconds, bool snap) {
        if (_kind != kind || !Equals(_target, target)) {
            _reveal?.Cancel();
            _from = _kind == kind ? _box : null;
            _start = seconds;
            _target = target;
            _kind = kind;
            _progress = 0;
            SetColor(DropVerdict.Allowed);
            IsVisible = true;
        }
        if (snap || !Motion.Enabled) _start = double.NegativeInfinity;
        double progress = Math.Clamp((seconds - _start) * 1000 / (int)MotionDuration.Slow, 0, 1);
        double t = Motion.Ease(progress * (int)MotionDuration.Slow / (int)MotionDuration.Normal, MotionEase.Emphasized);
        var box = t >= 1 || _from is not { } from ? bounds : new Rect(from.X + (bounds.X - from.X) * t, from.Y + (bounds.Y - from.Y) * t,
            from.Width + (bounds.Width - from.Width) * t, from.Height + (bounds.Height - from.Height) * t);
        if (_box != box || _progress != progress) {
            _box = box;
            SetProgress(progress);
        }
        return box;
    }

    public override void Render(DrawingContext context) {
        var brush = Stroke;
        if (_kind == Kind.None || brush == null) return;
        _pen ??= new Pen { Thickness = 2, LineCap = PenLineCap.Round };
        _pen.Brush = brush;
        var t = Motion.Ease(_progress, MotionEase.Enter);
        if (_kind == Kind.Insert) {
            var pin = new Point(_box.X + 3, _box.Y);
            context.DrawLine(_pen, pin, new Point(Math.Max(pin.X, _box.Right - 1), pin.Y));
            if (_progress < 1) {
                double size = 4 + 6 * t;
                using (context.PushOpacity(.28 * (1 - _progress))) context.DrawEllipse(brush, null, pin, size, size);
            }
            double radius = 3 + 1.6 * (1 - Motion.Ease(_progress, MotionEase.Spring));
            context.DrawEllipse(brush, null, pin, radius, radius);
            return;
        }
        var box = _kind is Kind.Scope or Kind.Selected || _kind == Kind.Receive && _box == default
            ? new Rect(Bounds.Size) : _box;
        if (box.Width <= 2 || box.Height <= 2) return;
        double corner = Math.Min(_kind is Kind.Receive or Kind.Selected ? 5 : 8, Math.Min(box.Width, box.Height) / 2);
        var frame = box.Deflate(1);
        if (_kind is not (Kind.Scope or Kind.Selected)) {
            double tint = (_kind == Kind.Receive ? .12 : .045) + .09 * (1 - t);
            using (context.PushOpacity(tint)) context.DrawRectangle(brush, null, frame, corner, corner);
        }
        if (_progress < 1) {
            double offset = _kind is Kind.Scope or Kind.Selected
                ? -Math.Min(5, Math.Min(frame.Width, frame.Height) / 2) * (1 - t) : 5 * t;
            using (context.PushOpacity(.42 * (1 - _progress)))
                context.DrawRectangle(null, _pen, frame.Inflate(offset), corner, corner);
        }
        context.DrawRectangle(null, _pen, frame, corner, corner);
    }
}
