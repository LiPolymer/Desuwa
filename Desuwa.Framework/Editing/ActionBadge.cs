using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Desuwa.Framework.Editing;

public enum ActionTone { Demonstration, Guidance, Success, Rejection, Collaboration }

/// <summary>Non-interactive caption hosted in a Canvas. The caller supplies viewport-local bounds
/// and a clock in seconds, so pauses and speed changes don't need a second timer.</summary>
public sealed class ActionBadge : Border {
    readonly TextBlock _caption = new() { FontSize = 12, FontWeight = FontWeight.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 4, 10, 5) };
    readonly ScaleTransform _fill = new();
    readonly TranslateTransform _rise = new();
    readonly Border _progress;
    object? _subject;
    ActionTone? _tone;
    IDisposable? _color;
    double _start;

    public ActionBadge() {
        IsHitTestVisible = IsVisible = false;
        CornerRadius = new CornerRadius(6);
        ClipToBounds = true;
        RenderTransform = _rise;
        _progress = new Border { Height = 2, VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransformOrigin = RelativePoint.TopLeft, RenderTransform = _fill };
        _caption.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextOnAccentFillColorPrimaryBrush"));
        _progress.Bind(BackgroundProperty, this.GetResourceObservable("TextOnAccentFillColorPrimaryBrush"));
        Child = new Grid { Children = { _caption, _progress } };
    }

    public void Clear() {
        _subject = null;
        IsVisible = false;
    }

    /// <summary>Keep the subject stable to update a label in place. Pass null for progress to hide the bar.</summary>
    public void Sample(object subject, string label, Rect target, Size viewport, double seconds,
        ActionTone tone = ActionTone.Demonstration, double? progress = null, bool snap = false, double exit = 0) {
        if (viewport.Width < 36 || viewport.Height < 30 || !target.Intersects(new Rect(viewport))) {
            Clear();
            return;
        }
        if (!Equals(_subject, subject)) {
            _subject = subject;
            _start = seconds;
        }
        if (snap || !Motion.Enabled) _start = double.NegativeInfinity;
        if (_tone != tone) {
            _tone = tone;
            _color?.Dispose();
            _color = this.Bind(BackgroundProperty, this.GetResourceObservable(tone switch {
                ActionTone.Success => "SystemFillColorSuccessBrush",
                ActionTone.Rejection => "SystemFillColorCriticalBrush",
                ActionTone.Collaboration => "SystemFillColorAttentionBrush",
                _ => "AccentFillColorDefaultBrush"
            }));
        }
        IsVisible = true;
        _caption.Text = label;
        _progress.IsVisible = progress.HasValue;
        _fill.ScaleX = Math.Clamp(progress ?? 0, 0, 1);
        MaxWidth = viewport.Width - 8;
        Measure(new Size(MaxWidth, double.PositiveInfinity));
        bool below = target.Top < DesiredSize.Height + 2 && target.Bottom + DesiredSize.Height <= viewport.Height;
        double y = below ? target.Bottom - 3 : target.Top - DesiredSize.Height + 3;
        Canvas.SetLeft(this, Math.Clamp(target.Left + 8, 4, Math.Max(4, viewport.Width - DesiredSize.Width - 4)));
        Canvas.SetTop(this, Math.Clamp(y, 2, Math.Max(2, viewport.Height - DesiredSize.Height - 2)));
        double age = seconds - _start;
        double t = (age - .08) / .18;
        double fade = snap || !Motion.Enabled ? (exit >= 1 ? 1 : 0) : Motion.Ease(exit);
        _rise.Y = (below ? -8 : 8) * (1 - Motion.Ease(t, MotionEase.Spring) + fade);
        double breath = tone == ActionTone.Guidance && Motion.Enabled ? .95 + .05 * Math.Cos(seconds * Math.PI) : 1;
        Opacity = Motion.Ease(t, MotionEase.WindowEnter) * (1 - fade) * breath;
    }
}
