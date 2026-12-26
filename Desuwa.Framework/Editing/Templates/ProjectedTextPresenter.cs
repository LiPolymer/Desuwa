using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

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
    readonly FormattedText _label;
    readonly IBrush _background;
    public override int Length { get; }
    public override TextRunProperties Properties { get; }
    public override Size Size { get; }
    public override double Baseline => _label.Baseline + 3;

    internal AtomicRun(Atom atom, TextRunProperties properties, TextPresenter presenter, bool selected) {
        Length = atom.Length;
        Properties = properties;
        string key = atom.Missing ? "SystemFillColorCriticalBrush" : "AccentTextFillColorPrimaryBrush";
        var ink = !selected && presenter.TryFindResource(key, presenter.ActualThemeVariant, out var resource) && resource is IBrush accent
            ? accent : properties.ForegroundBrush ?? Brushes.Gray;
        _background = selected ? Brushes.Transparent : ink;
        _label = new FormattedText((atom.Missing ? "!  " : "{}  ") + atom.Label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            properties.Typeface, properties.FontRenderingEmSize * .94, ink);
        Size = new Size(Math.Ceiling(_label.Width) + 16, Math.Ceiling(_label.Height) + 6);
    }

    public override void Draw(DrawingContext context, Point origin) {
        using (context.PushOpacity(.12))
            context.DrawRectangle(_background, null, new Rect(origin.X + 1, origin.Y, Size.Width - 2, Size.Height), 4, 4);
        context.DrawText(_label, origin + new Vector(8, 3));
    }
}
