using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.CorePlugin.Elements.Folder;
using Desuwa.CorePlugin.Sources.Media;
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
    CancellationToken _lifetime;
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

        BrowseField.Click += async (_, _) => {
            if (_target is not { } target || TopLevel.GetTopLevel(this) is not { } owner)
                return;
            var lifetime = _lifetime;
            var path = await FolderInspector.PickFolder(owner);
            if (path is not null && !lifetime.IsCancellationRequested && target == _target)
                target.FolderPath = path;
        };
        NextField.Click += (_, _) => _target?.RequestNext();

        IntervalField.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue is >= SlideshowElement.MinIntervalSeconds and <= SlideshowElement.MaxIntervalSeconds)
                target.IntervalSeconds = (int)Math.Round(e.NewValue);
            else
                Refresh(target);
        };
        TransitionField.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue is >= 0 and <= SlideshowElement.MaxTransitionMs)
                target.TransitionMs = (int)Math.Round(e.NewValue);
            else
                Refresh(target);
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
        _target = target;
        _lifetime = context.Lifetime;
        target.PropertyChanged += OnChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null)
            _target.PropertyChanged -= OnChanged;
        _target = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((SlideshowElement)sender!);

    void Refresh(SlideshowElement target) {
        _refreshing = true;
        try {
            FolderField.Text = string.IsNullOrWhiteSpace(target.FolderPath) ? "尚未选择文件夹" : MediaFiles.DisplayName(target.FolderPath);
            ToolTip.SetTip(FolderField, string.IsNullOrWhiteSpace(target.FolderPath) ? null : target.FolderPath);
            var images = MediaFiles.ScanImages(target.FolderPath);
            CountField.Text = string.IsNullOrWhiteSpace(target.FolderPath)
                ? "请选择包含壁纸图片的本地文件夹。"
                : $"共检测到 {images.Length} 张可用图片";
            NextField.IsEnabled = images.Length > 1;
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
