using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Elements.Typography;

public sealed class TypographyView : Control, IElementView<TypographyElement> {
    const double DefaultFontSize = 56;
    const FontWeight DefaultFontWeight = FontWeight.SemiBold;
    const double DefaultWrapWidth = 480;
    const double DefaultWrapHeight = 480;

    readonly BrushResolver _fillResolver = new();
    internal BrushResolver FillSlot => _fillResolver;
    readonly BrushResolver _strokeResolver = new();
    internal BrushResolver StrokeSlot => _strokeResolver;

    TypographyElement? _element;
    ElementContext? _context;
    ClockService? _clock;
    bool _clockSubscribed;
    IDisposable? _expressionSubscription;

    IBrush? _fillBrush;
    IBrush? _strokeBrush;
    string _resolvedText = string.Empty;

    Geometry? _cachedGeometry;
    Size _cachedMeasureSize;
    double _layoutConstraint = double.NaN;
    bool _geometryDirty = true;

    public void Mount(TypographyElement element, ElementContext context) {
        _element = element;
        _context = context;
        _clock = context.Services.GetService(typeof(ClockService)) as ClockService;
        element.PropertyChanged += OnElementChanged;
        context.PausedChanged += OnPausedChanged;
        UpdateSubscriptions();
        UpdateResolvedText();
        if (VisualRoot != null)
            ResolveBrushes(Bounds.Size);
        InvalidateLayout();
    }

    public void Unmount() {
        SetClockSubscribed(false);
        _expressionSubscription?.Dispose();
        _expressionSubscription = null;
        _context!.PausedChanged -= OnPausedChanged;
        if (_element is not null)
            _element.PropertyChanged -= OnElementChanged;
        _element = null;
        _context = null;
        _clock = null;
        _fillBrush = _fillResolver.Resolve(null, default);
        _strokeBrush = _strokeResolver.Resolve(null, default);
        _fillResolver.Dispose();
        _strokeResolver.Dispose();
        _cachedGeometry = null;
        _resolvedText = string.Empty;
    }

    void OnElementChanged(object? sender, PropertyChangedEventArgs e) {
        if (_element is null)
            return;
        if (e.PropertyName is nameof(TypographyElement.Text) or nameof(TypographyElement.TextExpression))
            UpdateSubscriptions();
        if (e.PropertyName is nameof(TypographyElement.Text) or nameof(TypographyElement.TextExpression) or nameof(TypographyElement.Uppercase))
            UpdateResolvedText();
        if (e.PropertyName is nameof(TypographyElement.Fill) or nameof(TypographyElement.Stroke) && VisualRoot != null)
            ResolveBrushes(Bounds.Size);
        InvalidateLayout();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == TextStyle.FontFamilyProperty ||
            change.Property == TextStyle.FontSizeProperty ||
            change.Property == TextStyle.FontWeightProperty ||
            change.Property == TextStyle.FontStyleProperty) {
            InvalidateLayout();
        } else if (change.Property == TextStyle.ForegroundProperty) {
            InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        if (_element is not null)
            ResolveBrushes(Bounds.Size);
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        _fillBrush = _fillResolver.Resolve(null, default);
        _strokeBrush = _strokeResolver.Resolve(null, default);
        base.OnDetachedFromVisualTree(e);
    }

    void OnPausedChanged(bool paused) {
        UpdateSubscriptions();
        if (!paused)
            RefreshText();
    }

    bool HasLiveUpdates => _context is { IsPaused: false, Purpose: not ScenePurpose.Thumbnail };

    void UpdateSubscriptions() {
        _expressionSubscription?.Dispose();
        _expressionSubscription = HasLiveUpdates && _element?.TextExpression is { } expression
            ? _context!.Expressions.Observe(expression, RefreshText) : null;
        if (!HasLiveUpdates)
            SetClockSubscribed(false);
    }

    void SetClockSubscribed(bool subscribe) {
        if (_clockSubscribed == subscribe || _clock is null)
            return;
        _clockSubscribed = subscribe;
        if (subscribe)
            _clock.Tick += OnClockTick;
        else
            _clock.Tick -= OnClockTick;
    }

    void OnClockTick(DateTimeOffset utcNow) => RefreshText(utcNow);

    void RefreshText() => RefreshText(_clock?.UtcNow ?? DateTimeOffset.UtcNow);

    void RefreshText(DateTimeOffset utcNow) {
        var previous = _resolvedText;
        UpdateResolvedText(utcNow);
        if (string.Equals(previous, _resolvedText, StringComparison.Ordinal))
            return;
        InvalidateLayout();
        ElementHost.GetContext(this)?.InvalidatePresentation();
    }

    void UpdateResolvedText() => UpdateResolvedText(_clock?.UtcNow ?? DateTimeOffset.UtcNow);

    void UpdateResolvedText(DateTimeOffset now) {
        var element = _element!;
        var text = element.TextExpression is { } expression ? _context!.Expressions.ReadText(expression) : null;
        SetClockSubscribed(text == null && HasLiveUpdates && TypographyElement.ContainsDynamicTokens(element.Text));
        text ??= TypographyElement.EvaluateText(element.Text, now, uppercase: false);
        _resolvedText = element.Uppercase ? text.ToUpper(CultureInfo.CurrentCulture) : text;
    }

    void InvalidateLayout() {
        _geometryDirty = true;
        InvalidateMeasure();
        InvalidateVisual();
    }

    void ResolveBrushes(Size size) {
        if (_element is null)
            return;
        _fillBrush = _fillResolver.Resolve(_element.Fill, size);
        _strokeBrush = _strokeResolver.Resolve(_element.Stroke, size);
    }

    protected override Size MeasureOverride(Size availableSize) {
        if (_element is null)
            return default;

        double constraint = _element.WrapText
            ? (_element.Vertical
                ? (double.IsFinite(availableSize.Height) ? availableSize.Height : DefaultWrapHeight)
                : (double.IsFinite(availableSize.Width) ? availableSize.Width : DefaultWrapWidth))
            : double.PositiveInfinity;

        EnsureGeometry(constraint);
        return _cachedMeasureSize;
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var arranged = base.ArrangeOverride(finalSize);
        if (_element is not null) {
            if (VisualRoot != null)
                ResolveBrushes(arranged);
            double constraint = _element.WrapText
                ? (_element.Vertical ? arranged.Height : arranged.Width)
                : double.PositiveInfinity;
            EnsureGeometry(constraint, arranged);
        }
        return arranged;
    }

    public override void Render(DrawingContext context) {
        if (_element is not { } element || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        double constraint = element.WrapText
            ? (element.Vertical ? Bounds.Height : Bounds.Width)
            : double.PositiveInfinity;
        EnsureGeometry(constraint, Bounds.Size);

        if (_cachedGeometry is null)
            return;

        var fill = ResolveEffectiveFill();
        var hasStroke = _strokeBrush is not null && element.StrokeThickness > 0;
        var pen = hasStroke
            ? new Pen(_strokeBrush, element.StrokeThickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round)
            : null;

        if (pen is not null)
            context.DrawGeometry(null, pen, _cachedGeometry);
        if (fill is not null)
            context.DrawGeometry(fill, null, _cachedGeometry);
    }

    IBrush? ResolveEffectiveFill() {
        if (_element?.Fill is not null)
            return _fillBrush;
        if (TextStyle.GetForeground(this) is { } inherited)
            return inherited;
        if (this.TryFindResource("TextFillColorPrimaryBrush", ActualThemeVariant, out var res) && res is IBrush themeBrush)
            return themeBrush;
        return Brushes.White;
    }

    void EnsureGeometry(double constraint, Size? targetBounds = null) {
        bool constraintChanged = double.IsNaN(_layoutConstraint)
            ? !double.IsNaN(constraint)
            : (double.IsInfinity(_layoutConstraint) != double.IsInfinity(constraint) ||
               (double.IsFinite(constraint) && Math.Abs(_layoutConstraint - constraint) > 0.5));

        if (!_geometryDirty && !constraintChanged && targetBounds is null)
            return;

        if (!_geometryDirty && !constraintChanged && targetBounds is { } tb &&
            Math.Abs(_cachedMeasureSize.Width - tb.Width) <= 0.5 &&
            Math.Abs(_cachedMeasureSize.Height - tb.Height) <= 0.5)
            return;

        _geometryDirty = false;
        _layoutConstraint = constraint;

        if (_element is not { } element || string.IsNullOrEmpty(_resolvedText)) {
            _cachedGeometry = null;
            _cachedMeasureSize = default;
            return;
        }

        var family = TextStyle.GetFontFamily(this) ?? FontFamily.Default;
        var fontSize = TextStyle.GetFontSize(this) ?? DefaultFontSize;
        var fontWeight = TextStyle.GetFontWeight(this) ?? DefaultFontWeight;
        var fontStyle = TextStyle.GetFontStyle(this) ?? FontStyle.Normal;
        var typeface = new Typeface(family, fontStyle, fontWeight);

        var strokePad = _strokeBrush is not null && element.StrokeThickness > 0
            ? element.StrokeThickness / 2.0
            : 0.0;

        if (element.Vertical) {
            BuildVerticalGeometry(element, typeface, fontSize, constraint, strokePad, targetBounds);
        } else if (Math.Abs(element.LetterSpacing) < 0.01) {
            BuildSimpleHorizontalGeometry(element, typeface, fontSize, constraint, strokePad, targetBounds);
        } else {
            BuildSpacedHorizontalGeometry(element, typeface, fontSize, constraint, strokePad, targetBounds);
        }
    }

    void BuildSimpleHorizontalGeometry(TypographyElement element, Typeface typeface, double fontSize,
        double constraint, double strokePad, Size? targetBounds) {
        var ft = new FormattedText(_resolvedText, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            typeface, fontSize, Brushes.Black) {
            TextAlignment = element.TextAlignment
        };

        var innerConstraint = double.IsFinite(constraint) ? Math.Max(1, constraint - strokePad * 2) : 0;
        if (innerConstraint > 0)
            ft.MaxTextWidth = innerConstraint;
        if (element.LineHeight > 0)
            ft.LineHeight = element.LineHeight;

        var contentW = Math.Max(1, ft.WidthIncludingTrailingWhitespace);
        var contentH = Math.Max(1, ft.Height);
        var boxW = targetBounds is { Width: > 0 } tbW ? tbW.Width : contentW + strokePad * 2;
        var boxH = targetBounds is { Height: > 0 } tbH ? tbH.Height : contentH + strokePad * 2;

        if (ft.MaxTextWidth <= 0 && boxW > contentW + strokePad * 2)
            ft.MaxTextWidth = Math.Max(1, boxW - strokePad * 2);

        _cachedMeasureSize = new Size(contentW + strokePad * 2, contentH + strokePad * 2);
        _cachedGeometry = ft.BuildGeometry(new Point(strokePad, strokePad));
    }

    void BuildSpacedHorizontalGeometry(TypographyElement element, Typeface typeface, double fontSize,
        double constraint, double strokePad, Size? targetBounds) {
        var innerMaxW = double.IsFinite(constraint)
            ? Math.Max(1, constraint - strokePad * 2)
            : double.PositiveInfinity;
        var lineStep = element.LineHeight > 0 ? element.LineHeight : fontSize * 1.25;
        var spacing = element.LetterSpacing;

        var lines = new List<(List<(FormattedText Ft, double Width)> Glyphs, double Width)>();
        foreach (var rawLine in _resolvedText.Replace("\r\n", "\n").Split('\n')) {
            var current = new List<(FormattedText Ft, double Width)>();
            double currentW = 0;

            var enumerator = StringInfo.GetTextElementEnumerator(rawLine);
            while (enumerator.MoveNext()) {
                var cluster = enumerator.GetTextElement();
                var ft = new FormattedText(cluster, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    typeface, fontSize, Brushes.Black);
                var gw = ft.WidthIncludingTrailingWhitespace;
                var nextW = current.Count == 0 ? gw : currentW + spacing + gw;

                if (element.WrapText && current.Count > 0 && nextW > innerMaxW) {
                    lines.Add((current, currentW));
                    current = [(ft, gw)];
                    currentW = gw;
                } else {
                    current.Add((ft, gw));
                    currentW = nextW;
                }
            }

            lines.Add((current, currentW));
        }

        double maxLineW = 0;
        foreach (var line in lines) {
            if (line.Width > maxLineW)
                maxLineW = line.Width;
        }

        double contentW = Math.Max(1, maxLineW);
        double contentH = Math.Max(1, lines.Count * lineStep);
        _cachedMeasureSize = new Size(contentW + strokePad * 2, contentH + strokePad * 2);

        double availW = targetBounds is { Width: > 0 } tb ? Math.Max(contentW, tb.Width - strokePad * 2) : contentW;
        var group = new GeometryGroup();
        double y = strokePad;

        foreach (var (glyphs, lineW) in lines) {
            double x = strokePad + element.TextAlignment switch {
                TextAlignment.Center => (availW - lineW) / 2.0,
                TextAlignment.Right => availW - lineW,
                _ => 0
            };

            double extraJustify = 0;
            if (element.TextAlignment == TextAlignment.Justify && glyphs.Count > 1 && availW > lineW)
                extraJustify = (availW - lineW) / (glyphs.Count - 1);

            for (int i = 0; i < glyphs.Count; i++) {
                var (ft, gw) = glyphs[i];
                if (ft.BuildGeometry(new Point(x, y)) is { } geom)
                    group.Children.Add(geom);
                x += gw + spacing + extraJustify;
            }
            y += lineStep;
        }

        _cachedGeometry = group.Children.Count > 0 ? group : null;
    }

    void BuildVerticalGeometry(TypographyElement element, Typeface typeface, double fontSize,
        double constraint, double strokePad, Size? targetBounds) {
        var innerMaxH = double.IsFinite(constraint)
            ? Math.Max(1, constraint - strokePad * 2)
            : double.PositiveInfinity;
        var spacing = element.LetterSpacing;

        var columns = new List<(List<(FormattedText Ft, double W, double H)> Glyphs, double ColW, double ColH)>();

        foreach (var rawCol in _resolvedText.Replace("\r\n", "\n").Split('\n')) {
            var current = new List<(FormattedText Ft, double W, double H)>();
            double colW = fontSize * 0.6;
            double colH = 0;

            var enumerator = StringInfo.GetTextElementEnumerator(rawCol);
            while (enumerator.MoveNext()) {
                var cluster = enumerator.GetTextElement();
                var ft = new FormattedText(cluster, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    typeface, fontSize, Brushes.Black);
                var gw = Math.Max(1, ft.WidthIncludingTrailingWhitespace);
                var gh = Math.Max(1, ft.Height);
                var nextH = current.Count == 0 ? gh : colH + spacing + gh;

                if (element.WrapText && current.Count > 0 && nextH > innerMaxH) {
                    columns.Add((current, colW, colH));
                    current = [(ft, gw, gh)];
                    colW = Math.Max(fontSize * 0.6, gw);
                    colH = gh;
                } else {
                    current.Add((ft, gw, gh));
                    colW = Math.Max(colW, gw);
                    colH = Math.Max(0, nextH);
                }
            }

            columns.Add((current, colW, colH));
        }

        double totalW = 0;
        double maxH = 0;
        var colSteps = new double[columns.Count];
        for (int i = 0; i < columns.Count; i++) {
            var step = element.LineHeight > 0 ? element.LineHeight : columns[i].ColW * 1.25;
            colSteps[i] = step;
            totalW += i == columns.Count - 1 ? columns[i].ColW : step;
            if (columns[i].ColH > maxH)
                maxH = columns[i].ColH;
        }

        double contentW = Math.Max(1, totalW);
        double contentH = Math.Max(1, maxH);
        _cachedMeasureSize = new Size(contentW + strokePad * 2, contentH + strokePad * 2);

        double availW = targetBounds is { Width: > 0 } tbW ? Math.Max(contentW, tbW.Width - strokePad * 2) : contentW;
        double availH = targetBounds is { Height: > 0 } tbH ? Math.Max(contentH, tbH.Height - strokePad * 2) : contentH;

        var group = new GeometryGroup();
        // Right-to-left column placement
        double colRight = strokePad + availW;

        for (int i = 0; i < columns.Count; i++) {
            var (glyphs, colW, colH) = columns[i];
            double colX = colRight - colW;
            double y = strokePad + element.TextAlignment switch {
                TextAlignment.Center => (availH - colH) / 2.0,
                TextAlignment.Right => availH - colH,
                _ => 0
            };

            foreach (var (ft, gw, gh) in glyphs) {
                double gx = colX + (colW - gw) / 2.0;
                if (ft.BuildGeometry(new Point(gx, y)) is { } geom)
                    group.Children.Add(geom);
                y += Math.Max(1, gh + spacing);
            }

            colRight -= colSteps[i];
        }

        _cachedGeometry = group.Children.Count > 0 ? group : null;
    }
}
