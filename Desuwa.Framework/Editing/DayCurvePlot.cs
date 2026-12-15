using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Desuwa.Framework.Properties;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Editing;

// There are two independent gestures: move the observation time, or reshape
// the curve under a stationary observation line. Only the latter edits a key.
internal sealed class DayCurvePlot : Control {
    readonly NumberProperty _field;
    readonly DayProgress _day;
    IPointer? _pointer;
    PropertyFrame? _previousTime;
    Point _down;
    int _index = -1;
    bool _moved;

    internal DayCurvePlot(NumberProperty field, DayProgress day) {
        _field = field;
        _day = day;
        Height = 168;
        Focusable = true;
        AutomationProperties.SetName(this, $"{field.Label} · 一天进度曲线");
    }

    internal ImmutableArray<DayKey> Points => _day.Draft is { } draft && draft.Field == _field
        ? draft.Keys : _field.Keys;
    internal DayKey? Moving => _index >= 0 && _moved ? Points[_index] : null;
    Rect Plot => new(45, 18, Bounds.Width - 63, Bounds.Height - 52);
    double Span => _field.Maximum - _field.Minimum;
    double X(int minute) => Plot.X + Plot.Width * minute / PropertyFrame.MinutesPerDay;
    double Y(double value) => Plot.Bottom - Plot.Height * ((value - _field.Minimum) / Span);
    Point Position(DayKey key) => new(X(key.Time.Minute), Y(key.Value));

    int Hit(Point point) {
        int nearest = -1;
        double distance = 11;
        for (int i = 0; i < _field.Keys.Length; i++) {
            Vector offset = point - Position(_field.Keys[i]);
            var d = offset.Length;
            if (d < distance) {
                nearest = i;
                distance = d;
            }
        }
        return nearest;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e) {
        if (_pointer != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        Focus();
        _down = e.GetPosition(this);
        _index = Hit(_down);
        _moved = false;
        _previousTime = _day.Preview;
        _pointer = e.Pointer;
        _pointer.Capture(this);
        if (_index < 0)
            MoveTo(_down, e.KeyModifiers);
        else
            _day.Preview = _day.Current;
        e.Handled = true;
    }

    static readonly Cursor DragPoint = new(StandardCursorType.SizeAll);
    static readonly Cursor Scrub = new(StandardCursorType.SizeWestEast);

    protected override void OnPointerMoved(PointerEventArgs e) {
        var point = e.GetPosition(this);
        if (_pointer == e.Pointer)
            MoveTo(point, e.KeyModifiers);
        else if (_pointer == null)
            Cursor = Hit(point) >= 0 ? DragPoint : Scrub;
    }

    void MoveTo(Point pointer, KeyModifiers modifiers) {
        var snap = modifiers.HasFlag(KeyModifiers.Shift) ? 60 : modifiers.HasFlag(KeyModifiers.Alt) ? 1 : 15;
        int Snap(double minutes) => (int)Math.Round(minutes / snap) * snap;
        if (_index < 0) {
            var minute = Snap((pointer.X - Plot.X) * PropertyFrame.MinutesPerDay / Plot.Width);
            _day.Preview = new PropertyFrame(Math.Clamp(minute, 0, PropertyFrame.MinutesPerDay - 1));
            return;
        }

        Vector delta = pointer - _down;
        if (!_moved && delta.Length < 3)
            return;
        _moved = true;
        var keys = _field.Keys;
        var key = keys[_index];
        int minuteBefore = _index == 0 ? -1 : keys[_index - 1].Time.Minute;
        int minuteAfter = _index == keys.Length - 1 ? PropertyFrame.MinutesPerDay : keys[_index + 1].Time.Minute;
        int t = Math.Abs(delta.X) < 3 ? key.Time.Minute :
            Math.Clamp(Snap(key.Time.Minute + delta.X * PropertyFrame.MinutesPerDay / Plot.Width), minuteBefore + 1, minuteAfter - 1);
        double value = key.Value;
        if (Math.Abs(delta.Y) >= 3) {
            double steps = (key.Value - delta.Y * Span / Plot.Height - _field.Minimum) / _field.Step;
            value = Math.Clamp(_field.Minimum + Math.Round(steps) * _field.Step, _field.Minimum, _field.Maximum);
        }
        var proposed = key with { Time = new PropertyFrame(t), Value = value };
        if (proposed != Points[_index])
            _day.Draft = new DayDraft(_field, keys.SetItem(_index, proposed));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        if (e.Pointer != _pointer || e.InitialPressMouseButton != MouseButton.Left)
            return;
        MoveTo(e.GetPosition(this), e.KeyModifiers);
        Finish(true);
        e.Handled = true;
    }

    void Finish(bool commit) {
        if (_pointer is not { } pointer)
            return;
        var index = _index;
        _index = -1;
        _pointer = null;
        if (pointer.Captured == this)
            pointer.Capture(null);

        if (index >= 0 && _day.Draft is { } draft) {
            if (commit && draft.Keys[index] != _field.Keys[index])
                _field.Replace(_field.Literal, draft.Keys);
            _day.Draft = null;
        }
        if (!commit)
            _day.Preview = _previousTime;
        else if (index >= 0 && !_moved)
            _day.Preview = _field.Keys[index].Time;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) {
        Finish(false);
        base.OnPointerCaptureLost(e);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        Finish(false);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnKeyDown(KeyEventArgs e) {
        if (e.Key == Key.Escape && _pointer != null) {
            Finish(false);
            e.Handled = true;
        } else if (_pointer == null && e.Key is Key.Left or Key.Right) {
            int step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 60 : 1;
            int t = _day.Current.Minute + (e.Key == Key.Right ? step : -step);
            _day.Preview = new PropertyFrame((t + PropertyFrame.MinutesPerDay) % PropertyFrame.MinutesPerDay);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    static readonly IBrush Night = Brush.Parse("#19223B");
    static readonly IBrush Daylight = new LinearGradientBrush {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        GradientStops = {
            new GradientStop(Color.Parse("#303465"), 0), new GradientStop(Color.Parse("#C78593"), .23),
            new GradientStop(Color.Parse("#FFD186"), .3), new GradientStop(Color.Parse("#85DEE0"), .5),
            new GradientStop(Color.Parse("#FFD186"), .7), new GradientStop(Color.Parse("#BF7584"), .77),
            new GradientStop(Color.Parse("#303465"), 1)
        }
    };
    static readonly IPen Grid = new Pen(Brush.Parse("#54475E89"), 1);
    static readonly IPen Stroke = new Pen(Brush.Parse("#87ECDC"), 2.5);
    static readonly IPen Hairline = new Pen(Brush.Parse("#A6FFFFFF"), 1);
    static readonly IPen Ring = new Pen(Night, 2);
    static readonly IBrush Caption = Brush.Parse("#BDCAE2");
    static readonly IBrush FocusPoint = Brush.Parse("#FFE0A5");

    public override void Render(DrawingContext context) {
        var rect = Plot;
        context.DrawRectangle(Night, null, new Rect(Bounds.Size), 10, 10);
        var points = Points;
        if (points.IsEmpty)
            return;

        void Label(string label, double x, double y, bool end = false) {
            var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Caption);
            context.DrawText(text, new Point(x - (end ? text.Width : text.Width / 2), y - text.Height / 2));
        }
        for (int i = 0; i <= 4; i++) {
            double y = rect.Y + rect.Height * i / 4;
            context.DrawLine(Grid, new Point(rect.X, y), new Point(rect.Right, y));
            if (i % 2 == 0)
                Label(((_field.Maximum - i * Span / 4) * _field.DisplayScale).ToString("0.##"), rect.X - 10, y, true);
            double x = X(i * 360);
            context.DrawLine(Grid, new Point(x, rect.Top), new Point(x, rect.Bottom));
            Label($"{i * 6:00}", x, rect.Bottom + 21);
        }
        context.DrawRectangle(Daylight, null, new Rect(rect.X, rect.Bottom + 8, rect.Width, 3), 1.5, 1.5);

        var path = new StreamGeometry();
        using (var pen = path.Open()) {
            var last = Position(points[^1]).WithX(X(points[^1].Time.Minute - PropertyFrame.MinutesPerDay));
            pen.BeginFigure(last, false);
            for (int i = 0; i <= points.Length; i++) {
                var a = points[i == 0 ? points.Length - 1 : i - 1];
                var next = i == points.Length ? Position(points[0]).WithX(X(points[0].Time.Minute + PropertyFrame.MinutesPerDay)) : Position(points[i]);
                if (a.Smooth) {
                    // Equal thirds on X give the same 3t²-2t³ as the runtime.
                    double third = (next.X - last.X) / 3;
                    pen.CubicBezierTo(last.WithX(last.X + third), next.WithX(next.X - third), next);
                } else {
                    pen.LineTo(next);
                }
                last = next;
            }
            pen.EndFigure(false);
        }
        using (context.PushClip(new Rect(rect.X, 0, rect.Width, Bounds.Height)))
            context.DrawGeometry(null, Stroke, path);

        var frame = _day.SampleFrame;
        var marker = new Point(X(frame.Minute), Y(frame[_field]));
        context.DrawLine(Hairline, marker.WithY(rect.Top - 6), marker.WithY(rect.Bottom + 6));
        foreach (var key in points) {
            var p = Position(key);
            bool active = key == Moving || key.Time.Minute == frame.Minute;
            context.DrawEllipse(active ? FocusPoint : Brushes.White, Ring, p, active ? 7 : 5.5, active ? 7 : 5.5);
        }
        context.DrawEllipse(FocusPoint, Ring, marker, 5, 5);
    }
}
