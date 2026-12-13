using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Elements.Folder;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.Slideshow;

public sealed class SlideshowInspector : UserControl, IInspector<SlideshowElement> {
    static readonly Stretch[] Stretches = [Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill];
    static readonly string[] StretchLabels = ["原始大小", "拉伸填满", "等比适应", "等比填满"];
    static readonly AlignmentX[] Horizontal = [AlignmentX.Left, AlignmentX.Center, AlignmentX.Right];
    static readonly string[] HorizontalLabels = ["左对齐", "居中", "右对齐"];
    static readonly AlignmentY[] Vertical = [AlignmentY.Top, AlignmentY.Center, AlignmentY.Bottom];
    static readonly string[] VerticalLabels = ["顶部对齐", "居中", "底部对齐"];

    readonly TextBlock _folder = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _count = new() { FontSize = 12, Opacity = 0.75 };
    readonly Button _browse = new() { Content = "选择文件夹…" };
    readonly Button _next = new() { Content = "切换下一张", HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly FANumberBox _interval = new() {
        Header = "切换间隔（秒）", Minimum = SlideshowElement.MinIntervalSeconds, Maximum = SlideshowElement.MaxIntervalSeconds,
        SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact
    };
    readonly FANumberBox _transition = new() {
        Header = "渐变时长（毫秒）", Minimum = 0, Maximum = SlideshowElement.MaxTransitionMs,
        SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact
    };
    readonly CheckBox _shuffle = new() { Content = "随机顺序" };
    readonly ComboBox _stretch = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = StretchLabels };
    readonly ComboBox _alignX = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = HorizontalLabels };
    readonly ComboBox _alignY = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = VerticalLabels };

    SlideshowElement? _target;
    CancellationToken _lifetime;
    bool _refreshing;

    SlideshowElement? Editing => _refreshing ? null : _target;

    public SlideshowInspector() {
        AutomationProperties.SetName(_folder, "壁纸文件夹");
        AutomationProperties.SetName(_interval, "切换间隔（秒）");
        AutomationProperties.SetName(_transition, "渐变时长（毫秒）");
        AutomationProperties.SetName(_stretch, "缩放方式");
        AutomationProperties.SetName(_alignX, "水平对齐");
        AutomationProperties.SetName(_alignY, "垂直对齐");

        _browse.Click += async (_, _) => {
            if (_target is not { } target || TopLevel.GetTopLevel(this) is not { } owner)
                return;
            var lifetime = _lifetime;
            var path = await FolderInspector.PickFolder(owner);
            if (path is not null && !lifetime.IsCancellationRequested && target == _target)
                target.FolderPath = path;
        };
        _next.Click += (_, _) => _target?.RequestNext();

        _interval.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue is >= SlideshowElement.MinIntervalSeconds and <= SlideshowElement.MaxIntervalSeconds)
                target.IntervalSeconds = (int)Math.Round(e.NewValue);
            else
                Refresh(target);
        };
        _transition.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue is >= 0 and <= SlideshowElement.MaxTransitionMs)
                target.TransitionMs = (int)Math.Round(e.NewValue);
            else
                Refresh(target);
        };
        _shuffle.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.Shuffle = _shuffle.IsChecked == true;
        };
        _stretch.SelectionChanged += (_, _) => {
            if (Editing is { } target && _stretch.SelectedIndex >= 0)
                target.Stretch = Stretches[_stretch.SelectedIndex];
        };
        _alignX.SelectionChanged += (_, _) => {
            if (Editing is { } target && _alignX.SelectedIndex >= 0)
                target.AlignmentX = Horizontal[_alignX.SelectedIndex];
        };
        _alignY.SelectionChanged += (_, _) => {
            if (Editing is { } target && _alignY.SelectedIndex >= 0)
                target.AlignmentY = Vertical[_alignY.SelectedIndex];
        };

        var folderRow = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8,
            Children = { _folder, _browse }
        };
        Avalonia.Controls.Grid.SetColumn(_browse, 1);

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                folderRow,
                _count,
                _next,
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _interval, _transition } },
                _shuffle,
                Field("缩放方式", _stretch),
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10,
                    Children = { Field("水平对齐", _alignX), Field("垂直对齐", _alignY) }
                }
            }
        };
    }

    static StackPanel Field(string label, Control control) => new() {
        Spacing = 4, Children = { new TextBlock { Text = label }, control }
    };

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
            _folder.Text = string.IsNullOrWhiteSpace(target.FolderPath) ? "尚未选择文件夹" : target.FolderPath;
            ToolTip.SetTip(_folder, string.IsNullOrWhiteSpace(target.FolderPath) ? null : target.FolderPath);
            var images = MediaFiles.ScanImages(target.FolderPath);
            _count.Text = string.IsNullOrWhiteSpace(target.FolderPath)
                ? "请选择包含壁纸图片的本地文件夹。"
                : $"共检测到 {images.Length} 张可用图片";
            _next.IsEnabled = images.Length > 1;
            _interval.Value = target.IntervalSeconds;
            _transition.Value = target.TransitionMs;
            _shuffle.IsChecked = target.Shuffle;
            _stretch.SelectedIndex = Array.IndexOf(Stretches, target.Stretch);
            _alignX.SelectedIndex = Array.IndexOf(Horizontal, target.AlignmentX);
            _alignY.SelectedIndex = Array.IndexOf(Vertical, target.AlignmentY);
        } finally {
            _refreshing = false;
        }
    }
}
