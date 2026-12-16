using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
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
    CancellationToken _lifetime;
    bool _refreshing;

    ImageElement? Editing => _refreshing ? null : _target;

    public ImageInspector() {
        InitializeComponent();
        StretchField.ItemsSource = StretchLabels;
        AlignXField.ItemsSource = HorizontalLabels;
        AlignYField.ItemsSource = VerticalLabels;
        InterpolationSlot.Content = _interpolation;
        SpeedField.Minimum = ImageElement.MinSpeed;
        SpeedField.Maximum = ImageElement.MaxSpeed;

        BrowseField.Click += async (_, _) => {
            if (_target is not { } target || TopLevel.GetTopLevel(this) is not { } owner)
                return;
            BrowseField.IsEnabled = false;
            NoticeField.IsVisible = false;
            var lifetime = _lifetime;
            try {
                var path = await PickImage(owner);
                if (path is not null && !lifetime.IsCancellationRequested && target == _target)
                    target.Path = path;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException) {
                if (target == _target) {
                    NoticeField.Text = $"无法选择图片：{ex.Message}";
                    NoticeField.IsVisible = true;
                }
            } finally {
                BrowseField.IsEnabled = true;
            }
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
        PlayingField.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.IsPlaying = PlayingField.IsChecked == true;
        };
        SpeedField.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue is >= ImageElement.MinSpeed and <= ImageElement.MaxSpeed)
                target.PlaybackSpeed = e.NewValue;
            else
                Refresh(target);
        };
    }

    internal static async Task<string?> PickImage(TopLevel owner) {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = "选择图片或动图", AllowMultiple = false,
            FileTypeFilter = [MediaFiles.Images, FilePickerFileTypes.All]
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
            PathField.Text = string.IsNullOrWhiteSpace(target.Path) ? "尚未选择图片" : MediaFiles.DisplayName(target.Path);
            ToolTip.SetTip(PathField, string.IsNullOrWhiteSpace(target.Path) ? null : target.Path);
            StretchField.SelectedIndex = Array.IndexOf(Stretches, target.Stretch);
            _interpolation.SelectedIndex = Array.IndexOf(MediaInterpolation.Modes, target.InterpolationMode);
            AlignXField.SelectedIndex = Array.IndexOf(Horizontal, target.AlignmentX);
            AlignYField.SelectedIndex = Array.IndexOf(Vertical, target.AlignmentY);
            AnimationSectionField.IsVisible = target.FrameCount > 1;
            FrameInfoField.Text = $"动图播放 · 共 {target.FrameCount} 帧";
            PlayingField.IsChecked = target.IsPlaying;
            SpeedField.Value = target.PlaybackSpeed;
        } finally {
            _refreshing = false;
        }
    }
}
