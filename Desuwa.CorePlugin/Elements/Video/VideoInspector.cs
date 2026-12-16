using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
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
    readonly CheckBox _disableAlpha = new() { Content = "禁用透明通道" };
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
    readonly SyncGroupBox _group = new() {
        MinimumPrefixLength = 1, IsTextCompletionEnabled = false,
        FilterMode = AutoCompleteFilterMode.StartsWith,
        HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 160,
        PlaceholderText = "留空独立播放"
    };
    readonly TextBlock _groupHint = new() { FontSize = 12, Opacity = 0.78, TextWrapping = TextWrapping.Wrap };
    VideoSyncGroups? _groups;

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
        AutomationProperties.SetName(_group, "同步组");
        _group.Populating += (_, _) => RefreshGroupChoices();
        _group.Accepted += name => {
            if (Editing is { } target) {
                target.SyncGroup = name.Trim();
                _group.Text = target.SyncGroup;
            }
        };
        _group.Canceled += () => _group.Text = _target?.SyncGroup ?? "";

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
        _disableAlpha.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.DisableAlpha = _disableAlpha.IsChecked == true;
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
            if (Editing is not { } target || target.SyncGroup.Length != 0)
                return;
            if (e.NewValue is >= VideoElement.MinSpeed and <= VideoElement.MaxSpeed)
                target.PlaybackSpeed = e.NewValue;
            else
                Refresh(target);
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
                _disableAlpha,
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _muted, _loop } },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _volumeBox, _volumeSlider } },
                Field("同步组", _group),
                _groupHint,
                _speed,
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
        _groups = context.Services.GetService(typeof(VideoSyncGroups)) as VideoSyncGroups;
        RefreshGroupChoices();
        _group.Text = target.SyncGroup;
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
        _groups = null;
        _group.IsDropDownOpen = false;
        _group.Text = "";
    }

    void RefreshGroupChoices() {
        var names = _groups?.Names ?? Array.Empty<string>();
        if (_group.ItemsSource is not string[] current || !current.SequenceEqual(names, StringComparer.Ordinal))
            _group.ItemsSource = names.ToArray();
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
            _disableAlpha.IsChecked = target.DisableAlpha;
            _volumeSlider.Value = _volumeBox.Value = Math.Round(target.Volume * 100);
            _volumeSlider.IsEnabled = _volumeBox.IsEnabled = !target.IsMuted;
            bool grouped = target.SyncGroup.Length != 0;
            if (!_group.IsKeyboardFocusWithin && !_group.IsDropDownOpen && _group.Text != target.SyncGroup)
                _group.Text = target.SyncGroup;
            _speed.Value = grouped ? 1 : target.PlaybackSpeed;
            _speed.IsEnabled = !grouped;
            _groupHint.Text = grouped
                ? "组内统一 1× 播放，各视频按自身时长及循环设置播放。"
                : "可选已有同步组，或输入新名称后按 Enter；留空独立播放。";
            _stretch.SelectedIndex = Array.IndexOf(Stretches, target.Stretch);
            _interpolation.SelectedIndex = Array.IndexOf(MediaInterpolation.Modes, target.InterpolationMode);
            _alignX.SelectedIndex = Array.IndexOf(Horizontal, target.AlignmentX);
            _alignY.SelectedIndex = Array.IndexOf(Vertical, target.AlignmentY);
        } finally {
            _refreshing = false;
        }
    }

    sealed class SyncGroupBox : AutoCompleteBox {
        protected override Type StyleKeyOverride => typeof(AutoCompleteBox);

        Popup? _popup;
        TextBox? _input;

        internal event Action<string>? Accepted;
        internal event Action? Canceled;

        internal SyncGroupBox() => AddHandler(KeyDownEvent, OnDraftKey, RoutingStrategies.Tunnel);

        protected override void OnApplyTemplate(TemplateAppliedEventArgs e) {
            if (_popup?.Child is { } previous)
                previous.RemoveHandler(PointerPressedEvent, OnSuggestionClick);
            base.OnApplyTemplate(e);
            _input = e.NameScope.Find<TextBox>("PART_TextBox");
            _popup = e.NameScope.Find<Popup>("PART_Popup");
            if (_popup?.Child is { } suggestions)
                suggestions.AddHandler(PointerPressedEvent, OnSuggestionClick, RoutingStrategies.Tunnel);
        }

        void OnSuggestionClick(object? sender, PointerPressedEventArgs e) {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not Control source)
                return;
            var item = source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>();
            if (item?.Content is not string name)
                return;
            Accepted?.Invoke(name);
            IsDropDownOpen = false;
            _input?.Focus();
            e.Handled = true;
        }

        void OnDraftKey(object? sender, KeyEventArgs e) {
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Enter or Key.Escape))
                return;
            if (_input?.GetVisualDescendants().OfType<TextPresenter>()
                .Any(p => !string.IsNullOrEmpty(p.PreeditText)) == true)
                return;
            if (e.Key == Key.Enter)
                Accepted?.Invoke(Text ?? "");
            else
                Canceled?.Invoke();
            IsDropDownOpen = false;
            e.Handled = true;
        }

        protected override void OnLostFocus(FocusChangedEventArgs e) {
            base.OnLostFocus(e);
            if (!IsKeyboardFocusWithin && !(e.NewFocusedElement is Avalonia.Visual next &&
                _popup?.Child is { } content && (content == next || content.IsVisualAncestorOf(next))))
                Canceled?.Invoke();
        }
    }
}
