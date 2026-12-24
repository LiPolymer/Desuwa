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

public sealed partial class NoteInspector : UserControl, IInspector<NoteElement> {
    static readonly TextAlignment[] Alignments = [
        TextAlignment.Left, TextAlignment.Center, TextAlignment.Right, TextAlignment.Justify
    ];
    static readonly string[] AlignmentLabels = ["左对齐", "居中", "右对齐", "两端对齐"];

    NoteElement? _target;
    bool _refreshing;

    NoteElement? Editing => _refreshing ? null : _target;

    public NoteInspector() {
        InitializeComponent();
        Alignment.ItemsSource = AlignmentLabels;
        AutomationProperties.SetName(TitleBox, "标题");
        AutomationProperties.SetName(BodyBox, "内容");
        AutomationProperties.SetName(Alignment, "文本对齐");
        AutomationProperties.SetName(LineHeightBox, "行高（DIP）");

        TitleBox.TextChanged += (_, _) => {
            if (Editing is { } target)
                target.Title = TitleBox.Text ?? string.Empty;
        };
        BodyBox.TextChanged += (_, _) => {
            if (Editing is { } target)
                target.Text = BodyBox.Text ?? string.Empty;
        };
        Alignment.SelectionChanged += (_, _) => {
            if (Editing is { } target && Alignment.SelectedIndex >= 0)
                target.TextAlignment = Alignments[Alignment.SelectedIndex];
        };
        WrapBody.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.WrapText = WrapBody.IsChecked == true;
        };

        void ApplyLineHeight() {
            if (Editing is not { } target)
                return;
            if (string.IsNullOrWhiteSpace(LineHeightBox.Text))
                target.LineHeight = 0;
            else if (double.TryParse(LineHeightBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) &&
                     value is >= NoteElement.MinLineHeight and <= NoteElement.MaxLineHeight)
                target.LineHeight = value;
            LineHeightBox.Text = target.LineHeight > 0 ? target.LineHeight.ToString(CultureInfo.CurrentCulture) : string.Empty;
        }
        LineHeightBox.LostFocus += (_, _) => ApplyLineHeight();
        LineHeightBox.KeyDown += (_, e) => {
            if (e.Key is not (Key.Enter or Key.Escape))
                return;
            e.Handled = true;
            if (e.Key == Key.Enter)
                ApplyLineHeight();
            else if (Editing is { } target)
                LineHeightBox.Text = target.LineHeight > 0 ? target.LineHeight.ToString(CultureInfo.CurrentCulture) : string.Empty;
            LineHeightBox.SelectAll();
        };
    }

    public void Mount(NoteElement target, InspectorContext context) {
        FieldHost.Identify(TitleBox, target, NoteElement.TitleField.Id);
        FieldHost.Identify(BodyBox, target, NoteElement.TextField.Id);
        FieldHost.Identify(WrapBody, target, NoteElement.WrapTextField.Id);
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
            if (TitleBox.Text != target.Title)
                TitleBox.Text = target.Title;
            if (BodyBox.Text != target.Text)
                BodyBox.Text = target.Text;
            Alignment.SelectedIndex = Array.IndexOf(Alignments, target.TextAlignment);
            WrapBody.IsChecked = target.WrapText;
            LineHeightBox.Text = target.LineHeight > 0 ? target.LineHeight.ToString(CultureInfo.CurrentCulture) : string.Empty;
        } finally {
            _refreshing = false;
        }
    }
}
