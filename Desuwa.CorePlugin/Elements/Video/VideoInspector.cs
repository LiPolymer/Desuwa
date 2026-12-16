using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Editing;
using Desuwa.Media;

namespace Desuwa.CorePlugin.Elements.Video;

public sealed partial class VideoInspector : UserControl, IInspector<VideoElement> {
    static readonly Stretch[] Stretches = [Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill];
    static readonly string[] StretchLabels = ["原始大小", "拉伸填满", "等比适应", "等比填满"];
    static readonly AlignmentX[] Horizontal = [AlignmentX.Left, AlignmentX.Center, AlignmentX.Right];
    static readonly string[] HorizontalLabels = ["左对齐", "居中", "右对齐"];
    static readonly AlignmentY[] Vertical = [AlignmentY.Top, AlignmentY.Center, AlignmentY.Bottom];
    static readonly string[] VerticalLabels = ["顶部对齐", "居中", "底部对齐"];

    readonly SyncGroupBox _group = new() {
        MinimumPrefixLength = 1, IsTextCompletionEnabled = false,
        FilterMode = AutoCompleteFilterMode.StartsWith,
        HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 160,
        PlaceholderText = "留空独立播放"
    };
    VideoSyncGroups? _groups;

    readonly ComboBox _interpolation = MediaInterpolation.CreatePicker();

    VideoElement? _target;
    CancellationToken _lifetime;
    bool _refreshing;

    VideoElement? Editing => _refreshing ? null : _target;

    public VideoInspector() {
        InitializeComponent();
        StretchField.ItemsSource = StretchLabels;
        AlignXField.ItemsSource = HorizontalLabels;
        AlignYField.ItemsSource = VerticalLabels;
        InterpolationSlot.Content = _interpolation;
        SpeedField.Minimum = VideoElement.MinSpeed;
        SpeedField.Maximum = VideoElement.MaxSpeed;
        GroupSlot.Content = _group;
        AutomationProperties.SetName(_group, "同步组");
        _group.Populating += (_, _) => RefreshGroupChoices();
        _group.Accepted += name => {
            if (Editing is { } target) {
                target.SyncGroup = name.Trim();
                _group.Text = target.SyncGroup;
            }
        };
        _group.Canceled += () => _group.Text = _target?.SyncGroup ?? "";


        BrowseField.Click += async (_, _) => {
            if (_target is not { } target || TopLevel.GetTopLevel(this) is not { } owner)
                return;
            BrowseField.IsEnabled = false;
            NoticeField.IsVisible = false;
            var lifetime = _lifetime;
            try {
                var path = await PickVideo(owner);
                if (path is not null && !lifetime.IsCancellationRequested && target == _target)
                    target.Path = path;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException) {
                if (target == _target) {
                    NoticeField.Text = $"无法选择视频：{ex.Message}";
                    NoticeField.IsVisible = true;
                }
            } finally {
                BrowseField.IsEnabled = true;
            }
        };

        MutedField.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.IsMuted = MutedField.IsChecked == true;
        };
        DisableAlphaField.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.DisableAlpha = DisableAlphaField.IsChecked == true;
        };
        LoopField.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.IsLooping = LoopField.IsChecked == true;
        };
        VolumeSliderField.ValueChanged += (_, e) => {
            if (Editing is { } target)
                target.Volume = e.NewValue / 100.0;
        };
        VolumeBoxField.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue is >= 0 and <= 100)
                target.Volume = e.NewValue / 100.0;
            else
                Refresh(target);
        };
        SpeedField.ValueChanged += (_, e) => {
            if (Editing is not { } target || target.SyncGroup.Length != 0)
                return;
            if (e.NewValue is >= VideoElement.MinSpeed and <= VideoElement.MaxSpeed)
                target.PlaybackSpeed = e.NewValue;
            else
                Refresh(target);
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
            PathField.Text = string.IsNullOrWhiteSpace(target.Path) ? "尚未选择视频" : MediaFiles.DisplayName(target.Path);
            ToolTip.SetTip(PathField, string.IsNullOrWhiteSpace(target.Path) ? null : target.Path);
            if (!string.IsNullOrWhiteSpace(target.StatusError)) {
                InfoField.IsVisible = false;
                NoticeField.Text = target.StatusError;
                NoticeField.IsVisible = true;
            } else {
                NoticeField.IsVisible = false;
                InfoField.IsVisible = target.VideoWidth > 0 && target.VideoHeight > 0;
                if (InfoField.IsVisible) {
                    var duration = TimeSpan.FromSeconds(target.DurationSeconds);
                    var durationText = duration.TotalHours >= 1
                        ? duration.ToString(@"hh\:mm\:ss")
                        : duration.ToString(@"mm\:ss");
                    InfoField.Text = $"分辨率 {target.VideoWidth} × {target.VideoHeight} · 时长 {durationText}";
                }
            }

            MutedField.IsChecked = target.IsMuted;
            LoopField.IsChecked = target.IsLooping;
            DisableAlphaField.IsChecked = target.DisableAlpha;
            VolumeSliderField.Value = VolumeBoxField.Value = Math.Round(target.Volume * 100);
            VolumeSliderField.IsEnabled = VolumeBoxField.IsEnabled = !target.IsMuted;
            bool grouped = target.SyncGroup.Length != 0;
            if (!_group.IsKeyboardFocusWithin && !_group.IsDropDownOpen && _group.Text != target.SyncGroup)
                _group.Text = target.SyncGroup;
            SpeedField.Value = grouped ? 1 : target.PlaybackSpeed;
            SpeedField.IsEnabled = !grouped;
            StretchField.SelectedIndex = Array.IndexOf(Stretches, target.Stretch);
            _interpolation.SelectedIndex = Array.IndexOf(MediaInterpolation.Modes, target.InterpolationMode);
            AlignXField.SelectedIndex = Array.IndexOf(Horizontal, target.AlignmentX);
            AlignYField.SelectedIndex = Array.IndexOf(Vertical, target.AlignmentY);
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
