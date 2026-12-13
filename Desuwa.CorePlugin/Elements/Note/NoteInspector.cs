using System.ComponentModel;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Note;

public sealed class NoteInspector : UserControl, IInspector<NoteElement> {
    static readonly TextAlignment[] Alignments = [
        TextAlignment.Left, TextAlignment.Center, TextAlignment.Right, TextAlignment.Justify
    ];
    static readonly string[] AlignmentLabels = ["左对齐", "居中", "右对齐", "两端对齐"];

    readonly TextBox _title = new() { PlaceholderText = "可选标题" };
    readonly TextBox _text = new() {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        MinHeight = 110, MaxHeight = 260, PlaceholderText = "输入便签内容…"
    };
    readonly ComboBox _alignment = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = AlignmentLabels };
    readonly TextBox _lineHeight = new() { PlaceholderText = "自动" };
    readonly CheckBox _wrap = new() { Content = "自动换行" };
    NoteElement? _target;
    bool _refreshing;

    NoteElement? Editing => _refreshing ? null : _target;

    public NoteInspector() {
        AutomationProperties.SetName(_title, "标题");
        AutomationProperties.SetName(_text, "内容");
        AutomationProperties.SetName(_alignment, "文本对齐");
        AutomationProperties.SetName(_lineHeight, "行高（DIP）");

        _title.TextChanged += (_, _) => {
            if (Editing is { } target)
                target.Title = _title.Text ?? string.Empty;
        };
        _text.TextChanged += (_, _) => {
            if (Editing is { } target)
                target.Text = _text.Text ?? string.Empty;
        };
        _alignment.SelectionChanged += (_, _) => {
            if (Editing is { } target && _alignment.SelectedIndex >= 0)
                target.TextAlignment = Alignments[_alignment.SelectedIndex];
        };
        _wrap.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.WrapText = _wrap.IsChecked == true;
        };

        void ApplyLineHeight() {
            if (Editing is not { } target)
                return;
            if (string.IsNullOrWhiteSpace(_lineHeight.Text))
                target.LineHeight = 0;
            else if (double.TryParse(_lineHeight.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) &&
                     value is >= NoteElement.MinLineHeight and <= NoteElement.MaxLineHeight)
                target.LineHeight = value;
            _lineHeight.Text = target.LineHeight > 0 ? target.LineHeight.ToString(CultureInfo.CurrentCulture) : string.Empty;
        }
        _lineHeight.LostFocus += (_, _) => ApplyLineHeight();
        _lineHeight.KeyDown += (_, e) => {
            if (e.Key is not (Key.Enter or Key.Escape))
                return;
            e.Handled = true;
            if (e.Key == Key.Enter)
                ApplyLineHeight();
            else if (Editing is { } target)
                _lineHeight.Text = target.LineHeight > 0 ? target.LineHeight.ToString(CultureInfo.CurrentCulture) : string.Empty;
            _lineHeight.SelectAll();
        };

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                Field("标题", _title),
                Field("内容", _text),
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10,
                    Children = { Field("对齐方式", _alignment), Field("行高（DIP）", _lineHeight) }
                },
                _wrap
            }
        };
    }

    static StackPanel Field(string label, Control control) => new() {
        Spacing = 4, Children = { new TextBlock { Text = label }, control }
    };

    public void Mount(NoteElement target, InspectorContext context) {
        _target = target;
        target.PropertyChanged += OnChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null)
            _target.PropertyChanged -= OnChanged;
        _target = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((NoteElement)sender!);

    void Refresh(NoteElement target) {
        _refreshing = true;
        try {
            if (_title.Text != target.Title)
                _title.Text = target.Title;
            if (_text.Text != target.Text)
                _text.Text = target.Text;
            _alignment.SelectedIndex = Array.IndexOf(Alignments, target.TextAlignment);
            _wrap.IsChecked = target.WrapText;
            _lineHeight.Text = target.LineHeight > 0 ? target.LineHeight.ToString(CultureInfo.CurrentCulture) : string.Empty;
        } finally {
            _refreshing = false;
        }
    }
}
