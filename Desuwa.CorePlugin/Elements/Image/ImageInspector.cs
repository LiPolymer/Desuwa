using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Image;

public sealed partial class ImageInspector : UserControl, IInspector<ImageElement> {
    static readonly Stretch[] Stretches = [Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill];
    static readonly string[] StretchLabels = ["原始大小", "拉伸填满", "等比适应", "等比填满"];
    static readonly AlignmentX[] Horizontal = [AlignmentX.Left, AlignmentX.Center, AlignmentX.Right];
    static readonly string[] HorizontalLabels = ["左对齐", "居中", "右对齐"];
    static readonly AlignmentY[] Vertical = [AlignmentY.Top, AlignmentY.Center, AlignmentY.Bottom];
    static readonly string[] VerticalLabels = ["顶部对齐", "居中", "底部对齐"];

    readonly ComboBox _interpolation = MediaInterpolation.CreatePicker();

    ImageElement? _target;
    bool _refreshing;

    ImageElement? Editing => _refreshing ? null : _target;

    public ImageInspector() {
        InitializeComponent();
        StretchField.ItemsSource = StretchLabels;
        AlignXField.ItemsSource = HorizontalLabels;
        AlignYField.ItemsSource = VerticalLabels;
        InterpolationSlot.Content = _interpolation;

        SourceField.ValueChanged += source => {
            if (Editing is { } target)
                target.Source = source;
        };
        StretchField.SelectionChanged += (_, _) => {
            if (Editing is { } target && StretchField.SelectedIndex >= 0)
                target.Stretch = Stretches[StretchField.SelectedIndex];
        };
        _interpolation.SelectionChanged += (_, _) => {
            if (Editing is { } target && _interpolation.SelectedIndex >= 0)
                target.InterpolationMode = MediaInterpolation.Modes[_interpolation.SelectedIndex];
        };
        AlignXField.SelectionChanged += (_, _) => {
            if (Editing is { } target && AlignXField.SelectedIndex >= 0)
                target.AlignmentX = Horizontal[AlignXField.SelectedIndex];
        };
        AlignYField.SelectionChanged += (_, _) => {
            if (Editing is { } target && AlignYField.SelectedIndex >= 0)
                target.AlignmentY = Vertical[AlignYField.SelectedIndex];
        };
    }

    public void Mount(ImageElement target, InspectorContext context) {
        FieldHost.Identify(SourceField, target, "source");
        _target = target;
        SourceField.Bind(context.Services, MediaFiles.ImageSlot, context.Lifetime);
        PlaybackSlot.Content = context.EditFields(target, ImageElement.IsPlayingField, ImageElement.PlaybackSpeedField);
        target.PropertyChanged += OnChanged;
        target.FrameCountChanged += OnFrameCountChanged;
        Refresh(target);
        OnFrameCountChanged();
    }

    public void Unmount() {
        if (_target is not null) {
            _target.PropertyChanged -= OnChanged;
            _target.FrameCountChanged -= OnFrameCountChanged;
        }
        _target = null;
        PlaybackSlot.Content = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is not (nameof(ImageElement.IsPlaying) or nameof(ImageElement.PlaybackSpeed)))
            Refresh((ImageElement)sender!);
    }

    void OnFrameCountChanged() {
        if (_target is not { } target) return;
        AnimationSectionField.IsVisible = target.FrameCount > 1;
        if (target.FrameCount > 1)
            FrameInfoField.Text = $"动图播放 · 共 {target.FrameCount} 帧";
    }

    void Refresh(ImageElement target) {
        _refreshing = true;
        try {
            SourceField.Value = target.Source;
            StretchField.SelectedIndex = Array.IndexOf(Stretches, target.Stretch);
            _interpolation.SelectedIndex = Array.IndexOf(MediaInterpolation.Modes, target.InterpolationMode);
            AlignXField.SelectedIndex = Array.IndexOf(Horizontal, target.AlignmentX);
            AlignYField.SelectedIndex = Array.IndexOf(Vertical, target.AlignmentY);
        } finally {
            _refreshing = false;
        }
    }
}
