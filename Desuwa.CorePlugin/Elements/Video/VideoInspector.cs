using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Editing;
using Desuwa.Media;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.Video;

public sealed class VideoInspector : UserControl, IInspector<VideoElement> {
    static readonly Stretch[] Stretches = [Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill];
    static readonly string[] StretchLabels = ["原始大小", "拉伸填满", "等比适应", "等比填满"];
    static readonly AlignmentX[] Horizontal = [AlignmentX.Left, AlignmentX.Center, AlignmentX.Right];
    static readonly string[] HorizontalLabels = ["左对齐", "居中", "右对齐"];
    static readonly AlignmentY[] Vertical = [AlignmentY.Top, AlignmentY.Center, AlignmentY.Bottom];
    static readonly string[] VerticalLabels = ["顶部对齐", "居中", "底部对齐"];

    readonly TextBlock _path = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Button _browse = new() { Content = "选择视频…" };
    readonly TextBlock _info = new() { FontSize = 12, Opacity = 0.78, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _notice = new() { IsVisible = false, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed };
    readonly CheckBox _muted = new() { Content = "静音" };
    readonly CheckBox _loop = new() { Content = "循环播放" };
    readonly Slider _volumeSlider = new() {
        Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly FANumberBox _volumeBox = new() {
        Header = "音量（%）", Minimum = 0, Maximum = 100,
        SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact
    };
    readonly FANumberBox _speed = new() {
        Header = "播放速度", Minimum = VideoElement.MinSpeed, Maximum = VideoElement.MaxSpeed, SmallChange = 0.1,
        SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact, SimpleNumberFormat = "0.##"
    };
    static readonly VideoAlphaMode[] AlphaModes = [VideoAlphaMode.Source, VideoAlphaMode.SideBySide];
    readonly ComboBox _alpha = new() {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = new[] { "跟随视频", "左彩图 / 右灰度遮罩" }
    };
    readonly ComboBox _stretch = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = StretchLabels };
    readonly ComboBox _interpolation = MediaInterpolation.CreatePicker();
    readonly ComboBox _alignX = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = HorizontalLabels };
    readonly ComboBox _alignY = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = VerticalLabels };

    VideoElement? _target;
    CancellationToken _lifetime;
    bool _refreshing;

    VideoElement? Editing => _refreshing ? null : _target;

    public VideoInspector() {
        AutomationProperties.SetName(_path, "视频路径");
        AutomationProperties.SetName(_volumeSlider, "音量");
        AutomationProperties.SetName(_volumeBox, "音量（%）");
        AutomationProperties.SetName(_speed, "播放速度");
        AutomationProperties.SetName(_alpha, "透明度来源");
        AutomationProperties.SetName(_stretch, "缩放方式");
        AutomationProperties.SetName(_alignX, "水平对齐");
        AutomationProperties.SetName(_alignY, "垂直对齐");

        _browse.Click += async (_, _) => {
            if (_target is not { } target || TopLevel.GetTopLevel(this) is not { } owner)
                return;
            _browse.IsEnabled = false;
            _notice.IsVisible = false;
            var lifetime = _lifetime;
            try {
                var path = await PickVideo(owner);
                if (path is not null && !lifetime.IsCancellationRequested && target == _target)
                    target.Path = path;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException) {
                if (target == _target) {
                    _notice.Text = $"无法选择视频：{ex.Message}";
                    _notice.IsVisible = true;
                }
            } finally {
                _browse.IsEnabled = true;
            }
        };

        _muted.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.IsMuted = _muted.IsChecked == true;
        };
        _loop.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.IsLooping = _loop.IsChecked == true;
        };
        _volumeSlider.ValueChanged += (_, e) => {
            if (Editing is { } target)
                target.Volume = e.NewValue / 100.0;
        };
        _volumeBox.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue is >= 0 and <= 100)
                target.Volume = e.NewValue / 100.0;
            else
                Refresh(target);
        };
        _speed.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue is >= VideoElement.MinSpeed and <= VideoElement.MaxSpeed)
                target.PlaybackSpeed = e.NewValue;
            else
                Refresh(target);
        };
        ToolTip.SetTip(_alpha, "左右遮罩：MP4 / MOV 的 H.264 8-bit 4:2:0 视频，左半颜色，右半灰度遮罩（黑透明、白不透明）。");
        _alpha.SelectionChanged += (_, _) => {
            if (Editing is { } target && _alpha.SelectedIndex >= 0)
                target.AlphaMode = AlphaModes[_alpha.SelectedIndex];
        };
        _stretch.SelectionChanged += (_, _) => {
            if (Editing is { } target && _stretch.SelectedIndex >= 0)
                target.Stretch = Stretches[_stretch.SelectedIndex];
        };
        _interpolation.SelectionChanged += (_, _) => {
            if (Editing is { } target && _interpolation.SelectedIndex >= 0)
                target.InterpolationMode = MediaInterpolation.Modes[_interpolation.SelectedIndex];
        };
        _alignX.SelectionChanged += (_, _) => {
            if (Editing is { } target && _alignX.SelectedIndex >= 0)
                target.AlignmentX = Horizontal[_alignX.SelectedIndex];
        };
        _alignY.SelectionChanged += (_, _) => {
            if (Editing is { } target && _alignY.SelectedIndex >= 0)
                target.AlignmentY = Vertical[_alignY.SelectedIndex];
        };

        var pathRow = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8,
            Children = { _path, _browse }
        };
        Avalonia.Controls.Grid.SetColumn(_browse, 1);

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                pathRow,
                _info,
                _notice,
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _muted, _loop } },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _volumeBox, _volumeSlider } },
                _speed,
                Field("透明度来源", _alpha),
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10,
                    Children = { Field("缩放方式", _stretch), Field("插值算法", _interpolation) }
                },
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

    internal static async Task<string?> PickVideo(TopLevel owner) {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = "选择视频", AllowMultiple = false,
            FileTypeFilter = [MediaFiles.Videos, FilePickerFileTypes.All]
        });
        using var file = files.FirstOrDefault();
        return file?.TryGetLocalPath();
    }

    public void Mount(VideoElement target, InspectorContext context) {
        _target = target;
        _lifetime = context.Lifetime;
        target.PropertyChanged += OnChanged;
        target.MetadataChanged += OnMetadataChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null) {
            _target.PropertyChanged -= OnChanged;
            _target.MetadataChanged -= OnMetadataChanged;
        }
        _target = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((VideoElement)sender!);
    void OnMetadataChanged() {
        if (_target is not null)
            Refresh(_target);
    }

    void Refresh(VideoElement target) {
        _refreshing = true;
        try {
            _path.Text = string.IsNullOrWhiteSpace(target.Path) ? "尚未选择视频" : target.Path;
            ToolTip.SetTip(_path, string.IsNullOrWhiteSpace(target.Path) ? null : target.Path);
            if (!string.IsNullOrWhiteSpace(target.StatusError)) {
                _info.IsVisible = false;
                _notice.Text = target.StatusError;
                _notice.IsVisible = true;
            } else {
                _notice.IsVisible = false;
                _info.IsVisible = target.VideoWidth > 0 && target.VideoHeight > 0;
                if (_info.IsVisible) {
                    var duration = TimeSpan.FromSeconds(target.DurationSeconds);
                    var durationText = duration.TotalHours >= 1
                        ? duration.ToString(@"hh\:mm\:ss")
                        : duration.ToString(@"mm\:ss");
                    _info.Text = $"分辨率 {target.VideoWidth} × {target.VideoHeight} · 时长 {durationText}";
                }
            }

            _muted.IsChecked = target.IsMuted;
            _loop.IsChecked = target.IsLooping;
            _volumeSlider.Value = _volumeBox.Value = Math.Round(target.Volume * 100);
            _volumeSlider.IsEnabled = _volumeBox.IsEnabled = !target.IsMuted;
            _speed.Value = target.PlaybackSpeed;
            _alpha.SelectedIndex = Array.IndexOf(AlphaModes, target.AlphaMode);
            _stretch.SelectedIndex = Array.IndexOf(Stretches, target.Stretch);
            _interpolation.SelectedIndex = Array.IndexOf(MediaInterpolation.Modes, target.InterpolationMode);
            _alignX.SelectedIndex = Array.IndexOf(Horizontal, target.AlignmentX);
            _alignY.SelectedIndex = Array.IndexOf(Vertical, target.AlignmentY);
        } finally {
            _refreshing = false;
        }
    }
}
