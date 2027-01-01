using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Ponder;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Editor;

// One keyboard latch per inspector. Leaving a title cancels progress, but only
// releasing W arms it again, so auto-repeat cannot start another lesson.
internal sealed class PonderShortcut : IDisposable {
    const int HoldMilliseconds = 650;
    readonly Window _window;
    readonly Action<TimeSpan> _tick;
    long _start;
    bool _down, _holding, _framePending, _disposed;
    Control? _title;
    Hint? _hint;
    Action? _open;

    sealed class Hint : Border {
        readonly ScaleTransform _progress = new(0, 1);
        readonly ScaleTransform _scale = new();
        readonly Border _fill;
        readonly MotionTrack _hover, _press, _release, _wave;
        bool _near;

        internal Hint() {
            IsVisible = IsHitTestVisible = false;
            Opacity = 0;
            ClipToBounds = true;
            CornerRadius = new CornerRadius(5);
            VerticalAlignment = VerticalAlignment.Center;
            Margin = new Thickness(4, 0, 0, 0);
            this.Bind(BackgroundProperty, this.GetResourceObservable("SubtleFillColorSecondaryBrush"));
            _fill = new Border { RenderTransform = _progress, RenderTransformOrigin = RelativePoint.TopLeft, Opacity = .35 };
            _fill.Bind(BackgroundProperty, _fill.GetResourceObservable("AccentFillColorDefaultBrush"));
            var key = new Border {
                RenderTransform = _scale, RenderTransformOrigin = RelativePoint.Center,
                CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0),
                BorderThickness = new Thickness(1, 1, 1, 2),
                Child = new TextBlock { Text = "W", FontSize = 11, FontWeight = FontWeight.Bold }
            };
            key.Bind(BackgroundProperty, key.GetResourceObservable("ControlFillColorDefaultBrush"));
            key.Bind(BorderBrushProperty, key.GetResourceObservable("ControlStrokeColorDefaultBrush"));
            var label = new StackPanel {
                Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(5, 2),
                Children = {
                    new TextBlock { Text = "按住", FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
                    key,
                    new TextBlock { Text = "寻思", FontSize = 11, VerticalAlignment = VerticalAlignment.Center }
                }
            };
            var expand = new ScaleTransform();
            var wave = new Border { RenderTransform = expand, Opacity = 0, CornerRadius = CornerRadius };
            wave.Bind(BackgroundProperty, wave.GetResourceObservable("AccentFillColorDefaultBrush"));
            _wave = new MotionTrack(this, t => {
                expand.ScaleX = expand.ScaleY = .15 + .95 * t;
                wave.Opacity = .46 * (1 - t);
            });
            Child = new Panel { Children = { _fill, wave, label } };
            _hover = new MotionTrack(this, value => Opacity = value);
            _press = new MotionTrack(this, value => _scale.ScaleX = _scale.ScaleY = value, 1);
            _release = new MotionTrack(this, value => _progress.ScaleX = value);
        }

        internal void Show() {
            IsVisible = true;
            _hover.To(1, MotionDuration.Fast, MotionEase.WindowEnter);
        }

        internal void Hide() {
            _hover.Snap(0);
            _wave.Snap(1);
            _press.Snap(1);
            _release.Snap(0);
            IsVisible = false;
        }

        internal void Press() {
            _near = false;
            _wave.Snap(1);
            _fill.Opacity = .35;
            _release.Snap(0);
            if (Motion.Enabled) _press.To(.88, MotionDuration.Instant, MotionEase.WindowEnter);
        }

        internal void UpdateProgress(double progress) {
            _progress.ScaleX = progress;
            if (_near || progress < .8) return;
            _near = true;
            _fill.Opacity = .5;
            if (Motion.Enabled) _press.To(1.04, MotionDuration.Fast, MotionEase.Enter);
        }

        internal void Release() {
            _release.Snap(_progress.ScaleX);
            _release.To(0, MotionDuration.Fast, MotionEase.Emphasized);
            _press.To(1, MotionDuration.Normal, MotionEase.Spring);
        }

        internal void Complete() {
            _progress.ScaleX = 1;
            _fill.Opacity = .6;
            if (Motion.Enabled) {
                _wave.Snap(0);
                _wave.To(1, MotionDuration.Slow, MotionEase.Enter);
                _press.To(1.14, MotionDuration.Instant, MotionEase.Enter, Release);
            } else Release();
        }
    }

    internal PonderShortcut(Window window) {
        _window = window;
        _tick = Tick;
        window.AddHandler(InputElement.KeyDownEvent, KeyDown, RoutingStrategies.Tunnel, true);
        window.AddHandler(InputElement.KeyUpEvent, KeyUp, RoutingStrategies.Tunnel, true);
        window.AddHandler(InputElement.PointerPressedEvent, Cancel, RoutingStrategies.Tunnel, true);
        window.Deactivated += Deactivated;
    }

    internal void Bind(Control title, Grid caption, IReadOnlyList<PonderDefinition> lessons,
        FAMenuFlyout menu, Action<PonderDefinition> open) {
        if (lessons.Count == 0) return;
        AddItems(menu);
        void AddItems(FAMenuFlyout target) {
            foreach (var lesson in lessons) {
                var item = new FAMenuFlyoutItem {
                    Text = lessons.Count == 1 ? "寻思" : $"寻思：{lesson.Title}",
                    IconSource = new FluentIconSource { Icon = Icon.Lightbulb }
                };
                item.Click += (_, _) => { target.Hide(); open(lesson); };
                target.Items.Add(item);
            }
        }
        void Open() {
            if (lessons.Count == 1) open(lessons[0]);
            else {
                var picker = new FAMenuFlyout();
                AddItems(picker);
                picker.ShowAt(title);
            }
        }

        var hint = new Hint();
        Grid.SetColumn(hint, caption.ColumnDefinitions.Count);
        caption.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        caption.Children.Add(hint);
        title.PointerEntered += (_, _) => {
            if (_disposed || _title == title) return;
            LeaveTitle();
            _title = title;
            _hint = hint;
            _open = Open;
            hint.Show();
        };
        void Leave(object? sender, EventArgs args) {
            if (_title == title) LeaveTitle();
        }
        title.PointerExited += Leave;
        title.DetachedFromVisualTree += Leave;
    }

    bool Available => _window.IsActive && _title is { IsPointerOver: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
        && _window.FocusManager?.GetFocusedElement() is not TextBox;

    void KeyDown(object? sender, KeyEventArgs e) {
        if (e.Key != Key.W) { Cancel(); return; }
        if (_down) {
            if (_holding) e.Handled = true;
            return;
        }
        _down = true;
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || !Available) return;
        e.Handled = true;
        _start = Stopwatch.GetTimestamp();
        _holding = true;
        _hint!.Press();
        RequestFrame();
    }

    void RequestFrame() {
        if (_framePending) return;
        _framePending = true;
        _window.RequestAnimationFrame(_tick);
    }

    void Tick(TimeSpan _) {
        _framePending = false;
        if (!_holding) return;
        if (!Available) { Cancel(); return; }
        double progress = Stopwatch.GetElapsedTime(_start).TotalMilliseconds / HoldMilliseconds;
        if (progress < 1) {
            _hint!.UpdateProgress(progress);
            RequestFrame();
            return;
        }
        _holding = false;
        _hint!.Complete();
        _open!();
    }

    void KeyUp(object? sender, KeyEventArgs e) {
        if (e.Key == Key.W) Deactivated(sender, e);
    }

    void Deactivated(object? sender, EventArgs e) {
        _down = false;
        Cancel();
    }

    void Cancel(object? sender = null, EventArgs? e = null) {
        if (!_holding) return;
        _holding = false;
        _hint!.Release();
    }

    void LeaveTitle() {
        _holding = false;
        _hint?.Hide();
        _title = null;
        _hint = null;
        _open = null;
    }

    public void Dispose() {
        _disposed = true;
        LeaveTitle();
        _window.RemoveHandler(InputElement.KeyDownEvent, KeyDown);
        _window.RemoveHandler(InputElement.KeyUpEvent, KeyUp);
        _window.RemoveHandler(InputElement.PointerPressedEvent, Cancel);
        _window.Deactivated -= Deactivated;
    }
}
