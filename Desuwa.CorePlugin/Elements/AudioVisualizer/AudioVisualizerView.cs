using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.CorePlugin.Paint;
using Desuwa.CorePlugin.Sources.Audio;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Elements.AudioVisualizer;

public sealed class AudioVisualizerView : Control, IElementView<AudioVisualizerElement> {
    static readonly Size DefaultLinearSize = new(380, 140);
    static readonly Size DefaultRingSize = new(240, 240);
    static readonly IBrush DefaultPeakBrush = new SolidColorBrush(Color.FromArgb(230, 255, 255, 255));

    BrushBinding? _fill, _peak;
    readonly BrushResolver _fillResolver = new();
    internal BrushResolver FillSlot => _fillResolver;
    readonly BrushResolver _peakResolver = new();
    internal BrushResolver PeakSlot => _peakResolver;
    readonly Pen _waveStrokePen = new(DefaultPeakBrush, 1.75) {
        LineCap = PenLineCap.Round,
        LineJoin = PenLineJoin.Round
    };
    readonly float[] _rawBands = new float[AudioCaptureService.BandCount];

    float[] _values = [];
    float[] _peaks = [];
    float[] _peakTimers = [];
    float[] _peakVelocities = [];
    Point[] _upperPoints = [];
    Point[] _lowerPoints = [];

    AudioVisualizerElement? _element;
    ElementContext? _context;
    AudioCaptureService? _service;
    bool _subscribed;
    bool _ticking;
    float _visibilityOpacity = 1f;

    public void Mount(AudioVisualizerElement element, ElementContext context) {
        _element = element;
        _context = context;
        _fillResolver.Mount(element.FillModel, context, this);
        _peakResolver.Mount(element.PeakFillModel, context, this);
        _fill = new(element.FillModel, context, InvalidateVisual);
        _peak = new(element.PeakFillModel, context, InvalidateVisual);
        if (IsLivePurpose(context.Purpose))
            _service = context.Services.Get<AudioCaptureService>();

        EnsureBufferCapacity(element.BarCount);
        element.PropertyChanged += OnElementPropertyChanged;
        context.PausedChanged += OnPausedChanged;

        if (!IsLivePurpose(context.Purpose)) {
            _visibilityOpacity = 1f;
            PopulateDemoCurve();
        } else {
            _visibilityOpacity = element.HideWhenSilent ? 0f : 1f;
            UpdateSubscription();
        }
    }

    public void Unmount() {
        StopTicking();
        UnsubscribeCapture();

        if (_context != null)
            _context.PausedChanged -= OnPausedChanged;
        if (_element != null)
            _element.PropertyChanged -= OnElementPropertyChanged;

        _fill?.Dispose();
        _peak?.Dispose();
        _fill = _peak = null;
        _fillResolver.Dispose();
        _peakResolver.Dispose();
        _element = null;
        _context = null;
        _service = null;
    }

    static bool IsLivePurpose(ScenePurpose purpose) =>
        purpose is ScenePurpose.Runtime or ScenePurpose.Editor;

    void OnPausedChanged(bool _) => UpdateSubscription();

    void OnElementPropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (_element is not { } element)
            return;

        if (e.PropertyName == nameof(AudioVisualizerElement.BarCount)) {
            EnsureBufferCapacity(element.BarCount);
            if (!IsLivePurpose(_context?.Purpose ?? ScenePurpose.Thumbnail))
                PopulateDemoCurve();
        } else if (e.PropertyName == nameof(AudioVisualizerElement.Style)) {
            InvalidateMeasure();
        } else if (e.PropertyName == nameof(AudioVisualizerElement.HideWhenSilent) && IsLivePurpose(_context?.Purpose ?? ScenePurpose.Thumbnail)) {
            if (!element.HideWhenSilent)
                _visibilityOpacity = 1f;
            EnsureTickingIfNeeded();
        }

        InvalidateVisual();
        _context?.InvalidatePresentation();
    }

    void UpdateSubscription() {
        bool shouldSubscribe = _element != null
            && _context is { IsPaused: false }
            && IsLivePurpose(_context.Purpose)
            && _service != null;

        if (shouldSubscribe && !_subscribed) {
            _subscribed = true;
            _service!.ActivityResumed += OnActivityResumed;
            _service.Subscribe();
            EnsureTickingIfNeeded();
        } else if (!shouldSubscribe && _subscribed) {
            StopTicking();
            UnsubscribeCapture();
        }
    }

    void UnsubscribeCapture() {
        if (_subscribed && _service != null) {
            _service.ActivityResumed -= OnActivityResumed;
            _service.Unsubscribe();
        }
        _subscribed = false;
    }

    void OnActivityResumed() {
        if (_subscribed)
            StartTicking();
    }

    void EnsureTickingIfNeeded() {
        if (!_subscribed || _service == null || _element == null)
            return;

        _service.CopySpectrum(_rawBands, out _, out bool isActive);
        float targetOpacity = _element.HideWhenSilent && !isActive ? 0f : 1f;
        if (isActive || HasNonZeroVisualState() || MathF.Abs(targetOpacity - _visibilityOpacity) > 0.002f)
            StartTicking();
    }

    void StartTicking() {
        if (_ticking || _context == null || _context.IsPaused || !IsLivePurpose(_context.Purpose))
            return;
        _ticking = true;
        _context.FrameTick += OnFrameTick;
    }

    void StopTicking() {
        if (!_ticking || _context == null)
            return;
        _ticking = false;
        _context.FrameTick -= OnFrameTick;
    }

    void OnFrameTick(TimeSpan delta) {
        if (_element is not { } element || _service == null) {
            StopTicking();
            return;
        }

        int barCount = Math.Clamp(element.BarCount, AudioVisualizerElement.MinBarCount, AudioVisualizerElement.MaxBarCount);
        EnsureBufferCapacity(barCount);

        _service.CopySpectrum(_rawBands, out _, out bool isActive);

        double dt = Math.Clamp(delta.TotalSeconds, 0.001, 0.1);
        float smoothing = (float)Math.Clamp(element.Smoothing, AudioVisualizerElement.MinSmoothing, AudioVisualizerElement.MaxSmoothing);
        float releaseAlpha = smoothing <= 0f ? 0f : MathF.Pow(smoothing, (float)(dt * 60.0));
        float attackAlpha = smoothing <= 0f ? 0f : MathF.Pow(smoothing * 0.35f, (float)(dt * 60.0));
        float sensitivity = (float)Math.Clamp(element.Sensitivity, AudioVisualizerElement.MinSensitivity, AudioVisualizerElement.MaxSensitivity);

        bool anyMoving = false;
        bool anyNonZero = false;

        for (int i = 0; i < barCount; i++) {
            float target = isActive ? SampleBand(barCount, i) * sensitivity : 0f;
            if (target > 0.85f)
                target = 0.85f + 0.15f * MathF.Tanh((target - 0.85f) / 0.15f);
            target = Math.Clamp(target, 0f, 1f);

            float current = _values[i];
            float alpha = target > current ? attackAlpha : releaseAlpha;
            float next = target + (current - target) * alpha;
            if (next < 0.0005f && target == 0f)
                next = 0f;

            if (MathF.Abs(next - current) > 0.0003f)
                anyMoving = true;
            if (next > 0.0005f)
                anyNonZero = true;

            _values[i] = next;

            // Peak hold + gravity
            if (next >= _peaks[i]) {
                if (MathF.Abs(next - _peaks[i]) > 0.0003f)
                    anyMoving = true;
                _peaks[i] = next;
                _peakTimers[i] = 0.18f;
                _peakVelocities[i] = 0f;
            } else if (_peaks[i] > 0f) {
                if (_peakTimers[i] > 0f) {
                    _peakTimers[i] -= (float)dt;
                } else {
                    _peakVelocities[i] += 2.2f * (float)dt;
                    float nextPeak = MathF.Max(next, _peaks[i] - _peakVelocities[i] * (float)dt);
                    if (nextPeak < 0.0005f && next == 0f)
                        nextPeak = 0f;
                    if (MathF.Abs(nextPeak - _peaks[i]) > 0.0003f)
                        anyMoving = true;
                    _peaks[i] = nextPeak;
                }
                if (_peaks[i] > 0.0005f)
                    anyNonZero = true;
            }
        }

        float targetOpacity = element.HideWhenSilent && !isActive ? 0f : 1f;
        if (MathF.Abs(targetOpacity - _visibilityOpacity) > 0.002f) {
            float speed = isActive ? 10f : 2.5f;
            float step = (float)(dt * speed);
            _visibilityOpacity = targetOpacity > _visibilityOpacity
                ? MathF.Min(targetOpacity, _visibilityOpacity + step)
                : MathF.Max(targetOpacity, _visibilityOpacity - step);
            anyMoving = true;
        } else {
            _visibilityOpacity = targetOpacity;
        }

        if (anyMoving || isActive) {
            InvalidateVisual();
            _context?.InvalidatePresentation();
        }

        if (!isActive && !anyNonZero && MathF.Abs(targetOpacity - _visibilityOpacity) <= 0.002f) {
            Array.Clear(_values);
            Array.Clear(_peaks);
            Array.Clear(_peakTimers);
            Array.Clear(_peakVelocities);
            _visibilityOpacity = targetOpacity;
            InvalidateVisual();
            _context?.InvalidatePresentation();
            StopTicking();
        }
    }

    float SampleBand(int barCount, int index) {
        if (barCount <= 1)
            return _rawBands[0];

        float pos = index * (float)(AudioCaptureService.BandCount - 1) / (barCount - 1);
        int lo = Math.Clamp((int)pos, 0, AudioCaptureService.BandCount - 1);
        int hi = Math.Min(lo + 1, AudioCaptureService.BandCount - 1);
        float frac = pos - lo;
        return _rawBands[lo] * (1f - frac) + _rawBands[hi] * frac;
    }

    bool HasNonZeroVisualState() {
        for (int i = 0; i < _values.Length; i++) {
            if (_values[i] > 0.0005f || _peaks[i] > 0.0005f)
                return true;
        }
        return false;
    }

    void EnsureBufferCapacity(int barCount) {
        int count = Math.Clamp(barCount, AudioVisualizerElement.MinBarCount, AudioVisualizerElement.MaxBarCount);
        if (_values.Length == count)
            return;

        _values = new float[count];
        _peaks = new float[count];
        _peakTimers = new float[count];
        _peakVelocities = new float[count];
        _upperPoints = new Point[count];
        _lowerPoints = new Point[count];
    }

    void PopulateDemoCurve() {
        int count = _values.Length;
        for (int i = 0; i < count; i++) {
            double t = count <= 1 ? 0.5 : (double)i / (count - 1);
            double envelope =
                0.68 * Math.Exp(-Math.Pow((t - 0.24) / 0.16, 2)) +
                0.82 * Math.Exp(-Math.Pow((t - 0.56) / 0.20, 2)) +
                0.42 * Math.Exp(-Math.Pow((t - 0.84) / 0.12, 2));
            double ripple = 0.10 * Math.Sin(t * Math.PI * 10.0) + 0.06 * Math.Cos(t * Math.PI * 5.0);
            float v = (float)Math.Clamp(0.14 + envelope * 0.72 + ripple, 0.08, 0.96);
            _values[i] = v;
            _peaks[i] = MathF.Min(1f, v + 0.07f);
        }
    }

    protected override Size MeasureOverride(Size availableSize) {
        var def = _element?.Style == VisualizerStyle.Ring ? DefaultRingSize : DefaultLinearSize;
        var infW = double.IsInfinity(availableSize.Width);
        var infH = double.IsInfinity(availableSize.Height);
        return new Size(
            infW ? def.Width : availableSize.Width,
            infH ? def.Height : availableSize.Height);
    }

    public override void Render(DrawingContext context) {
        if (_element is not { } element)
            return;

        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 1 || bounds.Height <= 1)
            return;

        if (_visibilityOpacity <= 0.001f)
            return;

        var fillBrush = _fillResolver.Resolve(_fill?.Value, bounds.Size);
        if (fillBrush == null)
            return;

        var peakBrush = _peakResolver.Resolve(_peak?.Value, bounds.Size) ?? DefaultPeakBrush;
        int count = Math.Clamp(element.BarCount, AudioVisualizerElement.MinBarCount, AudioVisualizerElement.MaxBarCount);
        EnsureBufferCapacity(count);

        using var clip = context.PushClip(bounds);
        using var opacity = _visibilityOpacity < 0.999f ? context.PushOpacity(_visibilityOpacity) : default;

        switch (element.Style) {
            case VisualizerStyle.Bars:
                RenderBars(context, bounds, element, fillBrush, peakBrush, count);
                break;
            case VisualizerStyle.MirrorWave:
                RenderMirrorWave(context, bounds, element, fillBrush, peakBrush, count);
                break;
            case VisualizerStyle.Ring:
                RenderRing(context, bounds, element, fillBrush, count);
                break;
            case VisualizerStyle.Dots:
                RenderDots(context, bounds, element, fillBrush, peakBrush, count);
                break;
        }
    }

    void RenderBars(DrawingContext context, Rect bounds, AudioVisualizerElement element,
        IBrush fillBrush, IBrush peakBrush, int count) {
        double spacing = Math.Min(element.BarSpacing, bounds.Width / Math.Max(1.0, count * 1.4));
        double barWidth = Math.Max(1.5, (bounds.Width - spacing * (count - 1)) / count);
        double stride = barWidth + spacing;
        double startX = Math.Max(0, (bounds.Width - (count * barWidth + (count - 1) * spacing)) * 0.5);
        double radius = Math.Min(element.CornerRadius, barWidth * 0.5);
        double minHeight = element.HideWhenSilent ? 0 : Math.Min(barWidth, 3.0);
        double peakHeight = Math.Clamp(barWidth * 0.35, 2.0, 4.5);
        double usableHeight = Math.Max(1.0, bounds.Height - (element.ShowPeaks ? peakHeight + 2.0 : 0.0));

        var mainGeo = new StreamGeometry();
        using (var ctx = mainGeo.Open()) {
            ctx.SetFillRule(FillRule.NonZero);
            for (int i = 0; i < count; i++) {
                double x = startX + i * stride;
                if (element.Mirror) {
                    double halfH = Math.Max(minHeight * 0.5, _values[i] * usableHeight * 0.5);
                    if (halfH > 0.1)
                        AddRoundedRect(ctx, x, bounds.Height * 0.5 - halfH, barWidth, halfH * 2.0, radius);
                } else {
                    double h = Math.Max(minHeight, _values[i] * usableHeight);
                    if (h > 0.1)
                        AddRoundedRect(ctx, x, bounds.Height - h, barWidth, h, radius);
                }
            }
        }
        FillBoundsGeometry(context, bounds, fillBrush, mainGeo);

        if (!element.ShowPeaks)
            return;

        var peakGeo = new StreamGeometry();
        bool hasPeaks = false;
        using (var ctx = peakGeo.Open()) {
            ctx.SetFillRule(FillRule.NonZero);
            for (int i = 0; i < count; i++) {
                float p = _peaks[i];
                if (p <= 0.008f)
                    continue;
                hasPeaks = true;
                double x = startX + i * stride;
                double capRadius = Math.Min(radius, peakHeight * 0.5);
                if (element.Mirror) {
                    double halfPeak = p * usableHeight * 0.5;
                    double centerY = bounds.Height * 0.5;
                    AddRoundedRect(ctx, x, Math.Max(0, centerY - halfPeak - peakHeight), barWidth, peakHeight, capRadius);
                    AddRoundedRect(ctx, x, Math.Min(bounds.Height - peakHeight, centerY + halfPeak), barWidth, peakHeight, capRadius);
                } else {
                    double y = Math.Max(0, bounds.Height - p * usableHeight - peakHeight);
                    AddRoundedRect(ctx, x, y, barWidth, peakHeight, capRadius);
                }
            }
        }
        if (hasPeaks)
            FillBoundsGeometry(context, bounds, peakBrush, peakGeo);
    }

    void RenderMirrorWave(DrawingContext context, Rect bounds, AudioVisualizerElement element,
        IBrush fillBrush, IBrush peakBrush, int count) {
        if (count < 2)
            return;

        double padding = 2.0;
        double usableH = Math.Max(2.0, bounds.Height - padding * 2.0);
        double minAmp = element.HideWhenSilent ? 0.0 : 1.5;

        if (!element.Mirror) {
            double bottom = bounds.Height;
            for (int i = 0; i < count; i++) {
                double x = i * bounds.Width / (count - 1);
                double y = Math.Clamp(bottom - Math.Max(minAmp, _values[i] * usableH), padding, bottom);
                _upperPoints[i] = new Point(x, y);
            }

            var fillGeo = new StreamGeometry();
            using (var ctx = fillGeo.Open()) {
                ctx.SetFillRule(FillRule.NonZero);
                ctx.BeginFigure(new Point(0, bottom), isFilled: true);
                ctx.LineTo(_upperPoints[0]);
                TraceCatmullRom(ctx, _upperPoints.AsSpan(0, count), forward: true, padding, bottom);
                ctx.LineTo(new Point(bounds.Width, bottom));
                ctx.EndFigure(isClosed: true);
            }
            FillBoundsGeometry(context, bounds, fillBrush, fillGeo);

            var strokeGeo = new StreamGeometry();
            using (var ctx = strokeGeo.Open()) {
                ctx.BeginFigure(_upperPoints[0], isFilled: false);
                TraceCatmullRom(ctx, _upperPoints.AsSpan(0, count), forward: true, padding, bottom);
                ctx.EndFigure(isClosed: false);
            }
            _waveStrokePen.Brush = peakBrush;
            context.DrawGeometry(null, _waveStrokePen, strokeGeo);
        } else {
            double centerY = bounds.Height * 0.5;
            double halfH = usableH * 0.5;
            for (int i = 0; i < count; i++) {
                double x = i * bounds.Width / (count - 1);
                double amp = Math.Max(minAmp, _values[i] * halfH);
                _upperPoints[i] = new Point(x, Math.Max(padding, centerY - amp));
                _lowerPoints[i] = new Point(x, Math.Min(bounds.Height - padding, centerY + amp));
            }

            var fillGeo = new StreamGeometry();
            using (var ctx = fillGeo.Open()) {
                ctx.SetFillRule(FillRule.NonZero);
                ctx.BeginFigure(_upperPoints[0], isFilled: true);
                TraceCatmullRom(ctx, _upperPoints.AsSpan(0, count), forward: true, padding, centerY);
                ctx.LineTo(_lowerPoints[count - 1]);
                TraceCatmullRom(ctx, _lowerPoints.AsSpan(0, count), forward: false, centerY, bounds.Height - padding);
                ctx.EndFigure(isClosed: true);
            }
            FillBoundsGeometry(context, bounds, fillBrush, fillGeo);

            var strokeGeo = new StreamGeometry();
            using (var ctx = strokeGeo.Open()) {
                ctx.BeginFigure(_upperPoints[0], isFilled: false);
                TraceCatmullRom(ctx, _upperPoints.AsSpan(0, count), forward: true, padding, centerY);
                ctx.EndFigure(isClosed: false);
                ctx.BeginFigure(_lowerPoints[0], isFilled: false);
                TraceCatmullRom(ctx, _lowerPoints.AsSpan(0, count), forward: true, centerY, bounds.Height - padding);
                ctx.EndFigure(isClosed: false);
            }
            _waveStrokePen.Brush = peakBrush;
            context.DrawGeometry(null, _waveStrokePen, strokeGeo);
        }
    }

    void RenderRing(DrawingContext context, Rect bounds, AudioVisualizerElement element,
        IBrush fillBrush, int count) {
        double cx = bounds.Width * 0.5;
        double cy = bounds.Height * 0.5;
        double maxRadius = Math.Min(bounds.Width, bounds.Height) * 0.5 - 2.0;
        if (maxRadius <= 8.0)
            return;

        double innerRatio = Math.Clamp(element.RingInnerRadius, AudioVisualizerElement.MinRingInnerRadius, AudioVisualizerElement.MaxRingInnerRadius);
        double innerR = maxRadius * innerRatio;
        double maxBarLen = Math.Max(4.0, maxRadius - innerR);
        double circumference = 2.0 * Math.PI * innerR;
        double slotArc = circumference / count;
        double barWidth = Math.Clamp(slotArc - element.BarSpacing * 0.5, 1.5, slotArc * 0.86);
        double halfW = barWidth * 0.5;
        double minLen = element.HideWhenSilent ? 0.0 : Math.Min(barWidth, 3.0);

        var geo = new StreamGeometry();
        using (var ctx = geo.Open()) {
            ctx.SetFillRule(FillRule.NonZero);
            for (int i = 0; i < count; i++) {
                double angle = -Math.PI * 0.5 + (2.0 * Math.PI * i / count);
                double ux = Math.Cos(angle);
                double uy = Math.Sin(angle);
                double tx = -uy;
                double ty = ux;

                double r0, r1;
                if (element.Mirror) {
                    double midR = innerR + maxBarLen * 0.35;
                    double amp = Math.Max(minLen * 0.5, _values[i] * maxBarLen);
                    r0 = Math.Max(4.0, midR - amp * 0.35);
                    r1 = Math.Min(maxRadius, midR + amp * 0.65);
                } else {
                    r0 = innerR;
                    r1 = innerR + Math.Max(minLen, _values[i] * maxBarLen);
                }

                double len = r1 - r0;
                if (len <= 0.2)
                    continue;

                double cr = Math.Clamp(element.CornerRadius, 0, Math.Min(halfW, len * 0.5));
                AddRotatedRoundedRect(ctx, cx, cy, ux, uy, tx, ty, r0, r1, halfW, cr);
            }
        }

        FillBoundsGeometry(context, bounds, fillBrush, geo);
    }

    void RenderDots(DrawingContext context, Rect bounds, AudioVisualizerElement element,
        IBrush fillBrush, IBrush peakBrush, int count) {
        double spacing = Math.Min(element.BarSpacing, bounds.Width / Math.Max(1.0, count * 1.4));
        double dotW = Math.Max(2.0, (bounds.Width - spacing * (count - 1)) / count);
        double strideX = dotW + spacing;
        double startX = Math.Max(0, (bounds.Width - (count * dotW + (count - 1) * spacing)) * 0.5);

        double dotH = Math.Clamp(dotW * 0.65, 2.5, 10.0);
        double gapY = Math.Clamp(element.BarSpacing * 0.65, 2.0, 8.0);
        double stepY = dotH + gapY;
        double radius = Math.Min(element.CornerRadius, Math.Min(dotW, dotH) * 0.5);

        var litGeo = new StreamGeometry();
        var peakGeo = new StreamGeometry();
        var dimGeo = !element.HideWhenSilent ? new StreamGeometry() : null;
        bool hasPeaks = false;

        using (var litCtx = litGeo.Open())
        using (var peakCtx = peakGeo.Open())
        using (var dimCtx = dimGeo?.Open()) {
            litCtx.SetFillRule(FillRule.NonZero);
            peakCtx.SetFillRule(FillRule.NonZero);
            dimCtx?.SetFillRule(FillRule.NonZero);

            if (!element.Mirror) {
                int rows = Math.Max(3, (int)Math.Floor((bounds.Height + gapY) / stepY));
                double totalH = rows * dotH + (rows - 1) * gapY;
                double baseBottom = bounds.Height - Math.Max(0, (bounds.Height - totalH) * 0.5);

                for (int i = 0; i < count; i++) {
                    double x = startX + i * strideX;
                    int litRows = Math.Clamp((int)Math.Round(_values[i] * rows), 0, rows);
                    int peakRow = element.ShowPeaks && _peaks[i] > 0.01f
                        ? Math.Clamp((int)Math.Round(_peaks[i] * rows) - 1, 0, rows - 1)
                        : -1;

                    for (int r = 0; r < rows; r++) {
                        double y = baseBottom - (r + 1) * dotH - r * gapY;
                        if (r == peakRow) {
                            hasPeaks = true;
                            AddRoundedRect(peakCtx, x, y, dotW, dotH, radius);
                        } else if (r < litRows) {
                            AddRoundedRect(litCtx, x, y, dotW, dotH, radius);
                        } else if (dimCtx != null) {
                            AddRoundedRect(dimCtx, x, y, dotW, dotH, radius);
                        }
                    }
                }
            } else {
                int halfRows = Math.Max(2, (int)Math.Floor((bounds.Height * 0.5) / stepY));
                double centerY = bounds.Height * 0.5;

                for (int i = 0; i < count; i++) {
                    double x = startX + i * strideX;
                    int litRows = Math.Clamp((int)Math.Round(_values[i] * halfRows), 0, halfRows);
                    int peakRow = element.ShowPeaks && _peaks[i] > 0.01f
                        ? Math.Clamp((int)Math.Round(_peaks[i] * halfRows) - 1, 0, halfRows - 1)
                        : -1;

                    for (int r = 0; r < halfRows; r++) {
                        double offset = gapY * 0.5 + r * stepY;
                        double yTop = centerY - offset - dotH;
                        double yBot = centerY + offset;

                        if (r == peakRow) {
                            hasPeaks = true;
                            AddRoundedRect(peakCtx, x, yTop, dotW, dotH, radius);
                            AddRoundedRect(peakCtx, x, yBot, dotW, dotH, radius);
                        } else if (r < litRows) {
                            AddRoundedRect(litCtx, x, yTop, dotW, dotH, radius);
                            AddRoundedRect(litCtx, x, yBot, dotW, dotH, radius);
                        } else if (dimCtx != null) {
                            AddRoundedRect(dimCtx, x, yTop, dotW, dotH, radius);
                            AddRoundedRect(dimCtx, x, yBot, dotW, dotH, radius);
                        }
                    }
                }
            }
        }

        if (dimGeo != null) {
            using (context.PushOpacity(0.10))
                FillBoundsGeometry(context, bounds, fillBrush, dimGeo);
        }
        FillBoundsGeometry(context, bounds, fillBrush, litGeo);
        if (hasPeaks)
            FillBoundsGeometry(context, bounds, peakBrush, peakGeo);
    }

    static void FillBoundsGeometry(DrawingContext context, Rect bounds, IBrush brush, Geometry geometry) {
        if (brush is SolidColorBrush) {
            context.DrawGeometry(brush, null, geometry);
            return;
        }

        using (context.PushGeometryClip(geometry)) {
            if (brush is ImageBrush { Source: Bitmap bitmap } image) {
                using var opacity = context.PushOpacity(image.Opacity);
                context.DrawImage(bitmap, image.DestinationRect.ToPixels(bounds.Size));
            } else {
                context.DrawRectangle(brush, null, bounds);
            }
        }
    }

    static void TraceCatmullRom(StreamGeometryContext ctx, ReadOnlySpan<Point> pts, bool forward, double minY, double maxY) {
        int n = pts.Length;
        if (n < 2)
            return;

        if (forward) {
            for (int i = 0; i < n - 1; i++) {
                var p0 = pts[Math.Max(0, i - 1)];
                var p1 = pts[i];
                var p2 = pts[i + 1];
                var p3 = pts[Math.Min(n - 1, i + 2)];

                var c1 = new Point(
                    p1.X + (p2.X - p0.X) / 6.0,
                    Math.Clamp(p1.Y + (p2.Y - p0.Y) / 6.0, minY, maxY));
                var c2 = new Point(
                    p2.X - (p3.X - p1.X) / 6.0,
                    Math.Clamp(p2.Y - (p3.Y - p1.Y) / 6.0, minY, maxY));
                ctx.CubicBezierTo(c1, c2, p2);
            }
        } else {
            for (int i = n - 1; i > 0; i--) {
                var p0 = pts[Math.Min(n - 1, i + 1)];
                var p1 = pts[i];
                var p2 = pts[i - 1];
                var p3 = pts[Math.Max(0, i - 2)];

                var c1 = new Point(
                    p1.X + (p2.X - p0.X) / 6.0,
                    Math.Clamp(p1.Y + (p2.Y - p0.Y) / 6.0, minY, maxY));
                var c2 = new Point(
                    p2.X - (p3.X - p1.X) / 6.0,
                    Math.Clamp(p2.Y - (p3.Y - p1.Y) / 6.0, minY, maxY));
                ctx.CubicBezierTo(c1, c2, p2);
            }
        }
    }

    static void AddRoundedRect(StreamGeometryContext ctx, double x, double y, double width, double height, double radius) {
        double r = Math.Clamp(radius, 0, Math.Min(width, height) * 0.5);
        if (r <= 0.2) {
            ctx.BeginFigure(new Point(x, y), isFilled: true);
            ctx.LineTo(new Point(x + width, y));
            ctx.LineTo(new Point(x + width, y + height));
            ctx.LineTo(new Point(x, y + height));
            ctx.EndFigure(isClosed: true);
            return;
        }

        var arc = new Size(r, r);
        ctx.BeginFigure(new Point(x + r, y), isFilled: true);
        ctx.LineTo(new Point(x + width - r, y));
        ctx.ArcTo(new Point(x + width, y + r), arc, 0, false, SweepDirection.Clockwise);
        ctx.LineTo(new Point(x + width, y + height - r));
        ctx.ArcTo(new Point(x + width - r, y + height), arc, 0, false, SweepDirection.Clockwise);
        ctx.LineTo(new Point(x + r, y + height));
        ctx.ArcTo(new Point(x, y + height - r), arc, 0, false, SweepDirection.Clockwise);
        ctx.LineTo(new Point(x, y + r));
        ctx.ArcTo(new Point(x + r, y), arc, 0, false, SweepDirection.Clockwise);
        ctx.EndFigure(isClosed: true);
    }

    static void AddRotatedRoundedRect(StreamGeometryContext ctx, double cx, double cy,
        double ux, double uy, double tx, double ty, double r0, double r1, double halfW, double cr) {
        Point P(double u, double t) => new(cx + u * ux + t * tx, cy + u * uy + t * ty);

        if (cr <= 0.2) {
            ctx.BeginFigure(P(r0, -halfW), isFilled: true);
            ctx.LineTo(P(r1, -halfW));
            ctx.LineTo(P(r1, halfW));
            ctx.LineTo(P(r0, halfW));
            ctx.EndFigure(isClosed: true);
            return;
        }

        var arc = new Size(cr, cr);
        ctx.BeginFigure(P(r0 + cr, -halfW), isFilled: true);
        ctx.LineTo(P(r1 - cr, -halfW));
        ctx.ArcTo(P(r1, -halfW + cr), arc, 0, false, SweepDirection.Clockwise);
        ctx.LineTo(P(r1, halfW - cr));
        ctx.ArcTo(P(r1 - cr, halfW), arc, 0, false, SweepDirection.Clockwise);
        ctx.LineTo(P(r0 + cr, halfW));
        ctx.ArcTo(P(r0, halfW - cr), arc, 0, false, SweepDirection.Clockwise);
        ctx.LineTo(P(r0, -halfW + cr));
        ctx.ArcTo(P(r0 + cr, -halfW), arc, 0, false, SweepDirection.Clockwise);
        ctx.EndFigure(isClosed: true);
    }
}
