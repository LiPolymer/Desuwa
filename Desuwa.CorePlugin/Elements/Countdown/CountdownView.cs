using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Elements.Countdown;

public sealed class CountdownView : UserControl, IElementView<CountdownElement> {
    readonly StackPanel _digitalRoot = new() { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock _digitalTitle = new() { HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.72 };
    readonly TextBlock _digitalPrimary = new() { HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock _digitalSecondary = new() { HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.62 };

    readonly StackPanel _barRoot = new() { Spacing = 8, MinWidth = 196 };
    readonly Grid _barHeader = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
    readonly TextBlock _barTitle = new() { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.82 };
    readonly TextBlock _barPrimary = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly LinearBarControl _barControl = new();
    readonly TextBlock _barSecondary = new() { Opacity = 0.60 };

    readonly Grid _ringRoot = new() { Width = 148, Height = 148 };
    readonly RingProgressControl _ringControl = new();
    readonly StackPanel _ringCenter = new() {
        Spacing = 2,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly TextBlock _ringTitle = new() { HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.72 };
    readonly TextBlock _ringPrimary = new() { HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock _ringSecondary = new() { HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.60 };

    ClockService? _service;
    CountdownElement? _element;
    ElementContext? _context;
    TimeZoneInfo? _zone;
    IDisposable? _foregroundBinding;
    bool _subscribed;

    string? _lastPrimary;
    string? _lastSecondary;
    double _lastProgress = -1;

    public CountdownView() {
        _digitalRoot.Children.Add(_digitalTitle);
        _digitalRoot.Children.Add(_digitalPrimary);
        _digitalRoot.Children.Add(_digitalSecondary);

        _barHeader.Children.Add(_barTitle);
        _barHeader.Children.Add(_barPrimary);
        Grid.SetColumn(_barPrimary, 1);
        _barRoot.Children.Add(_barHeader);
        _barRoot.Children.Add(_barControl);
        _barRoot.Children.Add(_barSecondary);

        _ringCenter.Children.Add(_ringTitle);
        _ringCenter.Children.Add(_ringPrimary);
        _ringCenter.Children.Add(_ringSecondary);
        _ringRoot.Children.Add(_ringControl);
        _ringRoot.Children.Add(_ringCenter);
    }

    public void Mount(CountdownElement element, ElementContext context) {
        _service = context.Services.GetService(typeof(ClockService)) as ClockService
            ?? throw new InvalidOperationException("A countdown requires the session clock service.");
        _element = element;
        _context = context;
        _foregroundBinding = this.Bind(ForegroundProperty, this.GetResourceObservable("TextFillColorPrimaryBrush"));
        TimeZoneInfo.TryFindSystemTimeZoneById(element.TimeZoneId, out _zone);

        element.PropertyChanged += OnSettingsChanged;
        context.PausedChanged += OnPausedChanged;
        PropertyChanged += OnStylePropertyChanged;

        UpdateSubscription();
        Render(_service.UtcNow, force: true);
    }

    public void Unmount() {
        Unsubscribe();
        PropertyChanged -= OnStylePropertyChanged;
        if (_context is not null)
            _context.PausedChanged -= OnPausedChanged;
        if (_element is not null)
            _element.PropertyChanged -= OnSettingsChanged;
        _foregroundBinding?.Dispose();
        _foregroundBinding = null;
        _element = null;
        _context = null;
        _service = null;
        _zone = null;
        _lastPrimary = null;
        _lastSecondary = null;
        _lastProgress = -1;
    }

    void OnPausedChanged(bool paused) => UpdateSubscription();

    void UpdateSubscription() {
        bool shouldSubscribe = _service is not null &&
                               _context is { IsPaused: false } &&
                               _context.Purpose != ScenePurpose.Thumbnail;
        if (shouldSubscribe && !_subscribed) {
            _subscribed = true;
            _service!.Tick += OnTick;
            Render(_service.UtcNow, force: true);
        } else if (!shouldSubscribe && _subscribed) {
            Unsubscribe();
        }
    }

    void Unsubscribe() {
        if (_subscribed && _service is not null)
            _service.Tick -= OnTick;
        _subscribed = false;
    }

    void OnTick(DateTimeOffset now) => Render(now, force: false);

    void OnSettingsChanged(object? sender, PropertyChangedEventArgs e) {
        if (_element is null || _service is null)
            return;
        if (e.PropertyName == nameof(CountdownElement.TimeZoneId))
            TimeZoneInfo.TryFindSystemTimeZoneById(_element.TimeZoneId, out _zone);
        Render(_service.UtcNow, force: true);
    }

    void OnStylePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        if (_service is null)
            return;
        if (e.Property == TextStyle.FontFamilyProperty ||
            e.Property == TextStyle.FontSizeProperty ||
            e.Property == TextStyle.FontWeightProperty ||
            e.Property == TextStyle.FontStyleProperty ||
            e.Property == TextStyle.ForegroundProperty ||
            e.Property == ForegroundProperty) {
            Render(_service.UtcNow, force: true);
        }
    }

    void Render(DateTimeOffset utcNow, bool force) {
        if (_element is not { } element)
            return;

        var zone = _zone ?? TimeZoneInfo.Local;
        var snap = element.ComputeSnapshot(utcNow, zone);

        bool textChanged = snap.PrimaryText != _lastPrimary || snap.SecondaryText != _lastSecondary;
        bool progressChanged = Math.Abs(snap.Progress - _lastProgress) >= 0.0005;
        if (!force && !textChanged && !progressChanged)
            return;

        _lastPrimary = snap.PrimaryText;
        _lastSecondary = snap.SecondaryText;
        _lastProgress = snap.Progress;

        var fontFamily = TextStyle.GetFontFamily(this);
        var baseSize = TextStyle.GetFontSize(this);
        var baseWeight = TextStyle.GetFontWeight(this);
        var fontStyle = TextStyle.GetFontStyle(this) ?? FontStyle.Normal;
        var primaryBrush = TextStyle.GetForeground(this) ?? Foreground ?? Brushes.White;
        var accentColor = element.AccentColor;
        var trackColor = primaryBrush is ISolidColorBrush solid
            ? Color.FromArgb(38, solid.Color.R, solid.Color.G, solid.Color.B)
            : Color.FromArgb(38, 255, 255, 255);

        string title = element.Title?.Trim() ?? string.Empty;
        bool hasTitle = !string.IsNullOrEmpty(title);
        bool hasSecondary = !string.IsNullOrEmpty(snap.SecondaryText);

        switch (element.DisplayStyle) {
            case CountdownDisplayStyle.Digital: {
                double primarySize = baseSize ?? 32;
                _digitalTitle.IsVisible = hasTitle;
                _digitalTitle.Text = title;
                ApplyTextStyle(_digitalTitle, fontFamily, Math.Max(10, primarySize * 0.42), FontWeight.Medium, fontStyle, primaryBrush);

                _digitalPrimary.Text = snap.PrimaryText;
                ApplyTextStyle(_digitalPrimary, fontFamily, primarySize, baseWeight ?? FontWeight.Bold, fontStyle, primaryBrush);

                _digitalSecondary.IsVisible = hasSecondary;
                _digitalSecondary.Text = snap.SecondaryText;
                ApplyTextStyle(_digitalSecondary, fontFamily, Math.Max(10, primarySize * 0.38), FontWeight.Normal, fontStyle, primaryBrush);

                if (!ReferenceEquals(Content, _digitalRoot))
                    Content = _digitalRoot;
                break;
            }
            case CountdownDisplayStyle.LinearBar: {
                double titleSize = baseSize ?? 13.5;
                _barTitle.IsVisible = hasTitle;
                _barTitle.Text = title;
                ApplyTextStyle(_barTitle, fontFamily, titleSize, FontWeight.Medium, fontStyle, primaryBrush);

                _barPrimary.Text = snap.PrimaryText;
                ApplyTextStyle(_barPrimary, fontFamily, titleSize * 1.12, baseWeight ?? FontWeight.SemiBold, fontStyle, primaryBrush);

                _barControl.Progress = snap.Progress;
                _barControl.Thickness = element.StrokeThickness;
                _barControl.AccentColor = accentColor;
                _barControl.TrackColor = trackColor;

                _barSecondary.IsVisible = hasSecondary;
                _barSecondary.Text = snap.SecondaryText;
                ApplyTextStyle(_barSecondary, fontFamily, Math.Max(9.5, titleSize * 0.82), FontWeight.Normal, fontStyle, primaryBrush);

                if (!ReferenceEquals(Content, _barRoot))
                    Content = _barRoot;
                break;
            }
            case CountdownDisplayStyle.Ring: {
                double metricSize = baseSize ?? 22;
                double ringDiameter = Math.Clamp(metricSize * 6.4, 116, 260);
                _ringRoot.Width = ringDiameter;
                _ringRoot.Height = ringDiameter;

                _ringControl.Progress = snap.Progress;
                _ringControl.Thickness = element.StrokeThickness;
                _ringControl.AccentColor = accentColor;
                _ringControl.TrackColor = trackColor;

                _ringTitle.IsVisible = hasTitle;
                _ringTitle.Text = title;
                _ringTitle.MaxWidth = ringDiameter * 0.68;
                _ringTitle.TextTrimming = TextTrimming.CharacterEllipsis;
                ApplyTextStyle(_ringTitle, fontFamily, Math.Max(9, metricSize * 0.50), FontWeight.Medium, fontStyle, primaryBrush);

                _ringPrimary.Text = snap.PrimaryText;
                ApplyTextStyle(_ringPrimary, fontFamily, metricSize, baseWeight ?? FontWeight.Bold, fontStyle, primaryBrush);

                _ringSecondary.IsVisible = hasSecondary;
                _ringSecondary.Text = snap.SecondaryText;
                _ringSecondary.MaxWidth = ringDiameter * 0.70;
                _ringSecondary.TextTrimming = TextTrimming.CharacterEllipsis;
                ApplyTextStyle(_ringSecondary, fontFamily, Math.Max(8.5, metricSize * 0.44), FontWeight.Normal, fontStyle, primaryBrush);

                if (!ReferenceEquals(Content, _ringRoot))
                    Content = _ringRoot;
                break;
            }
        }

        _context?.InvalidatePresentation();
    }

    static void ApplyTextStyle(TextBlock target, FontFamily? family, double size, FontWeight weight, FontStyle style, IBrush brush) {
        if (family is not null)
            target.FontFamily = family;
        else
            target.ClearValue(TextBlock.FontFamilyProperty);
        target.FontSize = size;
        target.FontWeight = weight;
        target.FontStyle = style;
        target.Foreground = brush;
    }

    sealed class LinearBarControl : Control {
        double _progress;
        double _thickness = 8;
        Color _accentColor = Color.Parse("#0078D4");
        Color _trackColor = Color.FromArgb(38, 255, 255, 255);

        public double Progress {
            get => _progress;
            set {
                var clamped = Math.Clamp(value, 0, 1);
                if (Math.Abs(_progress - clamped) > 0.0001) {
                    _progress = clamped;
                    InvalidateVisual();
                }
            }
        }

        public double Thickness {
            get => _thickness;
            set {
                var clamped = Math.Clamp(value, CountdownElement.MinStrokeThickness, CountdownElement.MaxStrokeThickness);
                if (Math.Abs(_thickness - clamped) > 0.01) {
                    _thickness = clamped;
                    Height = clamped;
                    InvalidateMeasure();
                    InvalidateVisual();
                }
            }
        }

        public Color AccentColor {
            get => _accentColor;
            set {
                if (_accentColor != value) {
                    _accentColor = value;
                    InvalidateVisual();
                }
            }
        }

        public Color TrackColor {
            get => _trackColor;
            set {
                if (_trackColor != value) {
                    _trackColor = value;
                    InvalidateVisual();
                }
            }
        }

        public LinearBarControl() {
            Height = _thickness;
            HorizontalAlignment = HorizontalAlignment.Stretch;
        }

        public override void Render(DrawingContext context) {
            var rect = new Rect(Bounds.Size);
            if (rect.Width <= 0 || rect.Height <= 0)
                return;

            double radius = rect.Height / 2.0;
            context.DrawRectangle(new SolidColorBrush(_trackColor), null, rect, radius, radius);

            double fillWidth = rect.Width * _progress;
            if (fillWidth > 0.5) {
                var fillRect = new Rect(0, 0, Math.Max(fillWidth, Math.Min(rect.Width, rect.Height)), rect.Height);
                context.DrawRectangle(new SolidColorBrush(_accentColor), null, fillRect, radius, radius);
            }
        }
    }

    sealed class RingProgressControl : Control {
        double _progress;
        double _thickness = 8;
        Color _accentColor = Color.Parse("#0078D4");
        Color _trackColor = Color.FromArgb(38, 255, 255, 255);

        public double Progress {
            get => _progress;
            set {
                var clamped = Math.Clamp(value, 0, 1);
                if (Math.Abs(_progress - clamped) > 0.0001) {
                    _progress = clamped;
                    InvalidateVisual();
                }
            }
        }

        public double Thickness {
            get => _thickness;
            set {
                var clamped = Math.Clamp(value, CountdownElement.MinStrokeThickness, CountdownElement.MaxStrokeThickness);
                if (Math.Abs(_thickness - clamped) > 0.01) {
                    _thickness = clamped;
                    InvalidateVisual();
                }
            }
        }

        public Color AccentColor {
            get => _accentColor;
            set {
                if (_accentColor != value) {
                    _accentColor = value;
                    InvalidateVisual();
                }
            }
        }

        public Color TrackColor {
            get => _trackColor;
            set {
                if (_trackColor != value) {
                    _trackColor = value;
                    InvalidateVisual();
                }
            }
        }

        public override void Render(DrawingContext context) {
            double size = Math.Min(Bounds.Width, Bounds.Height);
            double stroke = Math.Min(_thickness, size * 0.4);
            double radius = (size - stroke) / 2.0;
            if (radius <= 1)
                return;

            var center = new Point(Bounds.Width / 2.0, Bounds.Height / 2.0);
            var trackPen = new Pen(new SolidColorBrush(_trackColor), stroke);
            context.DrawEllipse(null, trackPen, center, radius, radius);

            if (_progress <= 0.0005)
                return;

            var accentPen = new Pen(new SolidColorBrush(_accentColor), stroke, lineCap: PenLineCap.Round);
            if (_progress >= 0.9995) {
                context.DrawEllipse(null, accentPen, center, radius, radius);
                return;
            }

            double angleDeg = _progress * 360.0;
            double startRad = -Math.PI / 2.0;
            double endRad = startRad + angleDeg * (Math.PI / 180.0);

            var startPoint = new Point(
                center.X + radius * Math.Cos(startRad),
                center.Y + radius * Math.Sin(startRad));
            var endPoint = new Point(
                center.X + radius * Math.Cos(endRad),
                center.Y + radius * Math.Sin(endRad));

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open()) {
                ctx.BeginFigure(startPoint, isFilled: false);
                ctx.ArcTo(endPoint, new Size(radius, radius), 0, angleDeg > 180.0, SweepDirection.Clockwise);
                ctx.EndFigure(isClosed: false);
            }
            context.DrawGeometry(null, accentPen, geometry);
        }
    }
}
