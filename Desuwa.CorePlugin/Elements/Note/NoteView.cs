using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Note;

public sealed class NoteView : UserControl, IElementView<NoteElement> {
    const double DefaultWrapWidth = 260;

    readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _body = new();
    readonly StackPanel _panel = new() { Spacing = 6 };
    NoteElement? _element;
    IDisposable? _foregroundBinding;
    IDisposable? _titleStyle;
    IDisposable? _bodyStyle;

    public NoteView() {
        _panel.Children.Add(_title);
        _panel.Children.Add(_body);
        Content = _panel;
    }

    public void Mount(NoteElement element, ElementContext context) {
        _element = element;
        _foregroundBinding = this.Bind(ForegroundProperty, this.GetResourceObservable("TextFillColorPrimaryBrush"));
        _titleStyle = TextStyle.Bind(_title, defaultFontSize: 17, defaultFontWeight: FontWeight.SemiBold);
        _bodyStyle = TextStyle.Bind(_body, defaultFontSize: 15);
        element.PropertyChanged += OnChanged;
        Apply(element);
    }

    public void Unmount() {
        if (_element is not null)
            _element.PropertyChanged -= OnChanged;
        _element = null;
        _titleStyle?.Dispose();
        _bodyStyle?.Dispose();
        _foregroundBinding?.Dispose();
        _titleStyle = null;
        _bodyStyle = null;
        _foregroundBinding = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (_element is not null)
            Apply(_element);
    }

    void Apply(NoteElement note) {
        var hasTitle = !string.IsNullOrWhiteSpace(note.Title);
        _title.Text = note.Title;
        _title.IsVisible = hasTitle;
        _title.TextAlignment = note.TextAlignment;

        _body.Text = note.Text;
        _body.IsVisible = !string.IsNullOrEmpty(note.Text) || !hasTitle;
        _body.TextAlignment = note.TextAlignment;
        _body.TextWrapping = note.WrapText ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _body.LineHeight = note.LineHeight > 0 ? note.LineHeight : double.NaN;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize) {
        if (_element is { WrapText: true } && double.IsInfinity(availableSize.Width))
            return base.MeasureOverride(new Size(DefaultWrapWidth, availableSize.Height));
        return base.MeasureOverride(availableSize);
    }
}
