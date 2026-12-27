using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Editing;

public sealed class ProjectedTextPresenter : TextPresenter {
    Size _constraint = Size.Infinity;
    internal void Refresh() => InvalidateTextLayout();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == PreeditTextProperty && !string.IsNullOrEmpty(PreeditText) && TemplatedParent is TemplateTextBox editor)
            editor.CloseCompletion();
    }

    protected override Size MeasureOverride(Size availableSize) {
        _constraint = availableSize;
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        if (Math.Abs(_constraint.Width - finalSize.Width) > .0001)
            _constraint = new Size(Math.Ceiling(finalSize.Width), double.PositiveInfinity);
        return base.ArrangeOverride(finalSize);
    }

    protected override TextLayout CreateTextLayout() {
        if (TemplatedParent is not TemplateTextBox box || PasswordChar != default ||
            box.Map.Atoms.Count == 0 || Text != box.Map.Source)
            return base.CreateTextLayout();

        var face = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch, FontVariations);
        var normal = new GenericTextRunProperties(face, FontSize, foregroundBrush: Foreground, fontFeatures: FontFeatures);
        var paragraph = new GenericTextParagraphProperties(FlowDirection, TextAlignment, true, false,
            normal, TextWrapping, LineHeight, 0, LetterSpacing);
        var source = new ProjectedSource(box.Map, this, normal);
        return new TextLayout(source, paragraph, maxWidth: _constraint.Width > 0 ? _constraint.Width : double.PositiveInfinity,
            maxHeight: _constraint.Height > 0 ? _constraint.Height : double.PositiveInfinity);
    }
}

// Composition occupies a temporary range in the layout only. Its characters never become tokens.
internal sealed class ProjectedSource : ITextSource {
    readonly Projection _map;
    readonly TextPresenter _presenter;
    readonly int _preStart, _start, _end;
    readonly string _preedit;
    readonly TextRunProperties _normal, _selected, _composing;

    internal ProjectedSource(Projection map, TextPresenter presenter, TextRunProperties normal) {
        _map = map;
        _presenter = presenter;
        _preedit = presenter.PreeditText ?? "";
        _preStart = _preedit.Length == 0 ? map.Source.Length : presenter.CaretIndex;
        _normal = _selected = _composing = normal;
        if (_preedit.Length != 0)
            _composing = new GenericTextRunProperties(normal.Typeface, presenter.FontSize, TextDecorations.Underline, presenter.Foreground);
        else if (presenter.ShowSelectionHighlight && presenter.SelectionStart != presenter.SelectionEnd) {
            _start = Math.Min(presenter.SelectionStart, presenter.SelectionEnd);
            _end = Math.Max(presenter.SelectionStart, presenter.SelectionEnd);
            if (presenter.SelectionForegroundBrush is { } brush)
                _selected = new GenericTextRunProperties(normal.Typeface, presenter.FontSize, foregroundBrush: brush);
        }
    }

    public TextRun? GetTextRun(int textSourceIndex) {
        int pos = textSourceIndex;
        if (pos >= _preStart) {
            if (pos < _preStart + _preedit.Length) return new TextCharacters(_preedit.AsMemory(pos - _preStart), _composing);
            pos -= _preedit.Length;
        }
        // Give the final drawable run a following boundary: otherwise Avalonia 12.2
        // measures a caret at the end of that run at its leading edge.
        if (pos == _map.Source.Length) return new TextEndOfParagraph();
        if (pos > _map.Source.Length) return null;
        int next = _map.Next(pos);
        int limit = _map.Source.Length;
        bool selected = pos >= _start && pos < _end;
        if (next < _map.Atoms.Count) {
            var atom = _map.Atoms[next];
            if (atom.Start == pos) return new AtomicRun(atom, selected ? _selected : _normal, _presenter, selected);
            limit = atom.Start;
        }
        if (pos < _preStart) limit = Math.Min(limit, _preStart);
        if (pos < _start) limit = Math.Min(limit, _start);
        if (selected) limit = Math.Min(limit, _end);
        return new TextCharacters(_map.Source.AsMemory(pos, limit - pos), selected ? _selected : _normal);
    }
}

internal sealed class AtomicRun : DrawableTextRun {
    const double OuterMarginX = 2;
    const double InnerPadX = 6;
    const double InnerPadY = 1;
    const double MarkerSize = 6;
    const double MarkerGap = 4.5;
    const double DetailGap = 3;

    readonly TemplateTokenTone _tone;
    readonly bool _selected;
    readonly FormattedText _label;
    readonly FormattedText? _detail;
    readonly IBrush _accent;
    readonly Pen _borderPen;

    public override int Length { get; }
    public override TextRunProperties Properties { get; }
    public override Size Size { get; }
    public override double Baseline => _label.Baseline + InnerPadY;

    internal AtomicRun(Atom atom, TextRunProperties properties, TextPresenter presenter, bool selected) {
        Length = atom.Length;
        Properties = properties;
        _tone = atom.Tone;
        _selected = selected;

        var fallbackInk = properties.ForegroundBrush ?? Brushes.Gray;
        IBrush ResolveBrush(string key, IBrush fallback) =>
            presenter.TryFindResource(key, presenter.ActualThemeVariant, out var res) && res is IBrush b ? b : fallback;

        IBrush labelInk;
        if (selected) {
            _accent = labelInk = fallbackInk;
        } else if (atom.Tone == TemplateTokenTone.Critical) {
            _accent = labelInk = ResolveBrush("SystemFillColorCriticalBrush", fallbackInk);
        } else if (atom.Tone == TemplateTokenTone.Neutral) {
            labelInk = ResolveBrush("TextFillColorPrimaryBrush", fallbackInk);
            _accent = ResolveBrush("TextFillColorSecondaryBrush", labelInk);
        } else {
            _accent = labelInk = ResolveBrush("AccentTextFillColorPrimaryBrush", fallbackInk);
        }

        double em = properties.FontRenderingEmSize * 0.88;
        _label = new FormattedText(atom.Label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            properties.Typeface, em, labelInk);

        double contentWidth = MarkerSize + MarkerGap + Math.Ceiling(_label.Width);
        if (!string.IsNullOrEmpty(atom.Detail)) {
            _detail = new FormattedText("· " + atom.Detail, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                properties.Typeface, em * 0.92, labelInk);
            contentWidth += DetailGap + Math.Ceiling(_detail.Width);
        }

        _borderPen = atom.Tone == TemplateTokenTone.Critical && !selected
            ? new Pen(_accent, 1, DashStyle.Dash)
            : new Pen(_accent, 1);

        Size = new Size(
            OuterMarginX * 2 + InnerPadX * 2 + contentWidth,
            Math.Ceiling(_label.Height) + InnerPadY * 2);
    }

    public override void Draw(DrawingContext context, Point origin) {
        var pillRect = new Rect(
            origin.X + OuterMarginX + 0.5,
            origin.Y + 0.5,
            Math.Max(0, Size.Width - OuterMarginX * 2 - 1),
            Math.Max(0, Size.Height - 1));

        double fillOpacity = _selected ? 0.24 : _tone == TemplateTokenTone.Neutral ? 0.08 : 0.13;
        double borderOpacity = _selected ? 0.65 : _tone == TemplateTokenTone.Critical ? 0.55 : _tone == TemplateTokenTone.Neutral ? 0.24 : 0.30;

        using (context.PushOpacity(fillOpacity))
            context.DrawRectangle(_accent, null, pillRect, 4.5, 4.5);
        using (context.PushOpacity(borderOpacity))
            context.DrawRectangle(null, _borderPen, pillRect, 4.5, 4.5);

        double markerX = origin.X + OuterMarginX + InnerPadX;
        double centerY = origin.Y + Size.Height * 0.5;
        DrawToneMarker(context, markerX, centerY);

        double textX = markerX + MarkerSize + MarkerGap;
        context.DrawText(_label, new Point(textX, origin.Y + InnerPadY));

        if (_detail != null) {
            double detailX = textX + Math.Ceiling(_label.Width) + DetailGap;
            double detailY = origin.Y + InnerPadY + (_label.Baseline - _detail.Baseline);
            using (context.PushOpacity(_selected ? 0.85 : 0.68))
                context.DrawText(_detail, new Point(detailX, detailY));
        }
    }

    // Domain-agnostic geometric tone markers (Accent = filled diamond, Neutral = ring, Critical = !).
    void DrawToneMarker(DrawingContext context, double x, double cy) {
        double cx = x + MarkerSize * 0.5;
        if (_tone == TemplateTokenTone.Accent) {
            double r = 2.6;
            var geom = new StreamGeometry();
            using (var g = geom.Open()) {
                g.BeginFigure(new Point(cx, cy - r), true);
                g.LineTo(new Point(cx + r, cy));
                g.LineTo(new Point(cx, cy + r));
                g.LineTo(new Point(cx - r, cy));
                g.EndFigure(true);
            }
            context.DrawGeometry(_accent, null, geom);
        } else if (_tone == TemplateTokenTone.Neutral) {
            var pen = new Pen(_accent, 1.25);
            context.DrawEllipse(null, pen, new Point(cx, cy), 2.5, 2.5);
        } else {
            var pen = new Pen(_accent, 1.35, lineCap: PenLineCap.Round);
            context.DrawLine(pen, new Point(cx, cy - 2.6), new Point(cx, cy + 0.4));
            context.DrawEllipse(_accent, null, new Point(cx, cy + 2.4), 0.9, 0.9);
        }
    }
}
