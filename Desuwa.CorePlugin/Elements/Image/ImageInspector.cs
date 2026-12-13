using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.Image;

public sealed class ImageInspector : UserControl, IInspector<ImageElement> {
    static readonly Stretch[] Stretches = [Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill];
    static readonly string[] StretchLabels = ["原始大小", "拉伸填满", "等比适应", "等比填满"];
    static readonly AlignmentX[] Horizontal = [AlignmentX.Left, AlignmentX.Center, AlignmentX.Right];
    static readonly string[] HorizontalLabels = ["左对齐", "居中", "右对齐"];
    static readonly AlignmentY[] Vertical = [AlignmentY.Top, AlignmentY.Center, AlignmentY.Bottom];
    static readonly string[] VerticalLabels = ["顶部对齐", "居中", "底部对齐"];
    static readonly BitmapInterpolationMode[] Interpolations = [
        BitmapInterpolationMode.None, BitmapInterpolationMode.LowQuality,
        BitmapInterpolationMode.MediumQuality, BitmapInterpolationMode.HighQuality
    ];
    static readonly string[] InterpolationLabels = ["邻近（像素锐利）", "低质量（双线性）", "中等", "高质量（平滑）"];

    readonly TextBlock _path = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Button _browse = new() { Content = "选择图片…" };
    readonly ComboBox _stretch = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = StretchLabels };
    readonly ComboBox _interpolation = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = InterpolationLabels };
    readonly ComboBox _alignX = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = HorizontalLabels };
    readonly ComboBox _alignY = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = VerticalLabels };
    readonly TextBlock _notice = new() { IsVisible = false, FontSize = 12, TextWrapping = TextWrapping.Wrap };

    readonly StackPanel _animationSection = new() { Spacing = 8, IsVisible = false };
    readonly TextBlock _frameInfo = new() { FontSize = 12, Opacity = 0.8 };
    readonly CheckBox _playing = new() { Content = "播放动图" };
    readonly FANumberBox _speed = new() {
        Header = "播放速度", Minimum = ImageElement.MinSpeed, Maximum = ImageElement.MaxSpeed, SmallChange = 0.1,
        SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact, SimpleNumberFormat = "0.##"
    };

    ImageElement? _target;
    CancellationToken _lifetime;
    bool _refreshing;

    ImageElement? Editing => _refreshing ? null : _target;

    public ImageInspector() {
        AutomationProperties.SetName(_path, "图片路径");
        AutomationProperties.SetName(_stretch, "缩放方式");
        AutomationProperties.SetName(_interpolation, "插值算法");
        AutomationProperties.SetName(_alignX, "水平对齐");
        AutomationProperties.SetName(_alignY, "垂直对齐");
        AutomationProperties.SetName(_speed, "播放速度");

        _browse.Click += async (_, _) => {
            if (_target is not { } target || TopLevel.GetTopLevel(this) is not { } owner)
                return;
            _browse.IsEnabled = false;
            _notice.IsVisible = false;
            var lifetime = _lifetime;
            try {
                var path = await PickImage(owner);
                if (path is not null && !lifetime.IsCancellationRequested && target == _target)
                    target.Path = path;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException) {
                if (target == _target) {
                    _notice.Text = $"无法选择图片：{ex.Message}";
                    _notice.IsVisible = true;
                }
            } finally {
                _browse.IsEnabled = true;
            }
        };

        _stretch.SelectionChanged += (_, _) => {
            if (Editing is { } target && _stretch.SelectedIndex >= 0)
                target.Stretch = Stretches[_stretch.SelectedIndex];
        };
        _interpolation.SelectionChanged += (_, _) => {
            if (Editing is { } target && _interpolation.SelectedIndex >= 0)
                target.InterpolationMode = Interpolations[_interpolation.SelectedIndex];
        };
        _alignX.SelectionChanged += (_, _) => {
            if (Editing is { } target && _alignX.SelectedIndex >= 0)
                target.AlignmentX = Horizontal[_alignX.SelectedIndex];
        };
        _alignY.SelectionChanged += (_, _) => {
            if (Editing is { } target && _alignY.SelectedIndex >= 0)
                target.AlignmentY = Vertical[_alignY.SelectedIndex];
        };
        _playing.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.IsPlaying = _playing.IsChecked == true;
        };
        _speed.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue is >= ImageElement.MinSpeed and <= ImageElement.MaxSpeed)
                target.PlaybackSpeed = e.NewValue;
            else
                Refresh(target);
        };

        var pathRow = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8,
            Children = { _path, _browse }
        };
        Avalonia.Controls.Grid.SetColumn(_browse, 1);

        _animationSection.Children.Add(_frameInfo);
        _animationSection.Children.Add(new UniformGrid {
            Columns = 2, ColumnSpacing = 10,
            Children = { _playing, _speed }
        });

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                pathRow,
                _notice,
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10,
                    Children = { Field("缩放方式", _stretch), Field("插值算法", _interpolation) }
                },
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10,
                    Children = { Field("水平对齐", _alignX), Field("垂直对齐", _alignY) }
                },
                _animationSection
            }
        };
    }

    static StackPanel Field(string label, Control control) => new() {
        Spacing = 4, Children = { new TextBlock { Text = label }, control }
    };

    internal static async Task<string?> PickImage(TopLevel owner) {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = "选择图片或动图", AllowMultiple = false,
            FileTypeFilter = [
                new FilePickerFileType("图片 / 动图") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp"] },
                FilePickerFileTypes.All
            ]
        });
        using var file = files.FirstOrDefault();
        return file?.TryGetLocalPath();
    }

    public void Mount(ImageElement target, InspectorContext context) {
        _target = target;
        _lifetime = context.Lifetime;
        target.PropertyChanged += OnChanged;
        target.FrameCountChanged += OnFrameCountChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null) {
            _target.PropertyChanged -= OnChanged;
            _target.FrameCountChanged -= OnFrameCountChanged;
        }
        _target = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((ImageElement)sender!);
    void OnFrameCountChanged() {
        if (_target is not null)
            Refresh(_target);
    }

    void Refresh(ImageElement target) {
        _refreshing = true;
        try {
            _path.Text = string.IsNullOrWhiteSpace(target.Path) ? "尚未选择图片" : target.Path;
            ToolTip.SetTip(_path, string.IsNullOrWhiteSpace(target.Path) ? null : target.Path);
            _stretch.SelectedIndex = Array.IndexOf(Stretches, target.Stretch);
            _interpolation.SelectedIndex = Array.IndexOf(Interpolations, target.InterpolationMode);
            _alignX.SelectedIndex = Array.IndexOf(Horizontal, target.AlignmentX);
            _alignY.SelectedIndex = Array.IndexOf(Vertical, target.AlignmentY);
            _animationSection.IsVisible = target.FrameCount > 1;
            _frameInfo.Text = $"动图播放 · 共 {target.FrameCount} 帧";
            _playing.IsChecked = target.IsPlaying;
            _speed.Value = target.PlaybackSpeed;
        } finally {
            _refreshing = false;
        }
    }
}
