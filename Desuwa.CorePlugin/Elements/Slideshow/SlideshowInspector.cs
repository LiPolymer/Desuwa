using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Slideshow;

public sealed partial class SlideshowInspector : UserControl, IInspector<SlideshowElement> {
    static readonly Stretch[] Stretches = [Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill];
    static readonly string[] StretchLabels = ["原始大小", "拉伸填满", "等比适应", "等比填满"];
    static readonly AlignmentX[] Horizontal = [AlignmentX.Left, AlignmentX.Center, AlignmentX.Right];
    static readonly string[] HorizontalLabels = ["左对齐", "居中", "右对齐"];
    static readonly AlignmentY[] Vertical = [AlignmentY.Top, AlignmentY.Center, AlignmentY.Bottom];
    static readonly string[] VerticalLabels = ["顶部对齐", "居中", "底部对齐"];

    SlideshowElement? _target;
    IServiceProvider? _services;
    bool _refreshing;

    SlideshowElement? Editing => _refreshing ? null : _target;

    public SlideshowInspector() {
        InitializeComponent();
        StretchField.ItemsSource = StretchLabels;
        AlignXField.ItemsSource = HorizontalLabels;
        AlignYField.ItemsSource = VerticalLabels;
        IntervalField.Minimum = SlideshowElement.MinIntervalSeconds;
        IntervalField.Maximum = SlideshowElement.MaxIntervalSeconds;
        TransitionField.Maximum = SlideshowElement.MaxTransitionMs;

        SourceField.ValueChanged += source => {
            if (Editing is { } target)
                target.Source = source;
        };
        NextField.Click += (_, _) => _target?.RequestNext();

        IntervalField.ValueChanged += (_, e) => {
            if (Editing is { } target)
                target.IntervalSeconds = (int)e.NewValue;
        };
        TransitionField.ValueChanged += (_, e) => {
            if (Editing is { } target)
                target.TransitionMs = (int)e.NewValue;
        };
        ShuffleField.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.Shuffle = ShuffleField.IsChecked == true;
        };
        StretchField.SelectionChanged += (_, _) => {
            if (Editing is { } target && StretchField.SelectedIndex >= 0)
                target.Stretch = Stretches[StretchField.SelectedIndex];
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

    public void Mount(SlideshowElement target, InspectorContext context) {
        FieldHost.Identify(SourceField, target, "source");
        FieldHost.Identify(ShuffleField, target, SlideshowElement.ShuffleField.Id);
        _target = target;
        _services = context.Services;
        SourceField.Bind(context.Services, MediaFiles.AlbumSlot, context.Lifetime);
        target.PropertyChanged += OnChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null)
            _target.PropertyChanged -= OnChanged;
        _target = null;
        _services = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((SlideshowElement)sender!, e.PropertyName);

    void Refresh(SlideshowElement target, string? propertyName = null) {
        _refreshing = true;
        try {
            if (propertyName is null or "" or nameof(SlideshowElement.Source)) {
                SourceField.Value = target.Source;
                var images = MediaFiles.ScanImages(target.Source.Resolve(_services!));
                CountField.Text = target.Source is null
                    ? "请选择包含壁纸图片的本地文件夹。"
                    : $"共检测到 {images.Length} 张可用图片";
                NextField.IsEnabled = images.Length > 1;
            }
            IntervalField.Value = target.IntervalSeconds;
            TransitionField.Value = target.TransitionMs;
            ShuffleField.IsChecked = target.Shuffle;
            StretchField.SelectedIndex = Array.IndexOf(Stretches, target.Stretch);
            AlignXField.SelectedIndex = Array.IndexOf(Horizontal, target.AlignmentX);
            AlignYField.SelectedIndex = Array.IndexOf(Vertical, target.AlignmentY);
        } finally {
            _refreshing = false;
        }
    }
}
