using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Image;

public sealed class ImageInspector : UserControl, IInspector<ImageElement> {
    static readonly Stretch[] Stretches = [Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill];
    static readonly string[] StretchLabels = ["原始大小", "拉伸填满", "等比适应", "等比填满"];
    static readonly AlignmentX[] Horizontal = [AlignmentX.Left, AlignmentX.Center, AlignmentX.Right];
    static readonly string[] HorizontalLabels = ["左对齐", "居中", "右对齐"];
    static readonly AlignmentY[] Vertical = [AlignmentY.Top, AlignmentY.Center, AlignmentY.Bottom];
    static readonly string[] VerticalLabels = ["顶部对齐", "居中", "底部对齐"];

    readonly TextBlock _path = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Button _browse = new() { Content = "选择图片…" };
    readonly ComboBox _stretch = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = StretchLabels };
    readonly ComboBox _alignX = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = HorizontalLabels };
    readonly ComboBox _alignY = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = VerticalLabels };
    readonly TextBlock _notice = new() { IsVisible = false, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    ImageElement? _target;
    CancellationToken _lifetime;
    bool _refreshing;

    ImageElement? Editing => _refreshing ? null : _target;

    public ImageInspector() {
        AutomationProperties.SetName(_path, "图片路径");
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
                _notice,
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

    internal static async Task<string?> PickImage(TopLevel owner) {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = "选择图片", AllowMultiple = false,
            FileTypeFilter = [
                new FilePickerFileType("图片") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp"] },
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
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null)
            _target.PropertyChanged -= OnChanged;
        _target = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((ImageElement)sender!);

    void Refresh(ImageElement target) {
        _refreshing = true;
        try {
            _path.Text = string.IsNullOrWhiteSpace(target.Path) ? "尚未选择图片" : target.Path;
            ToolTip.SetTip(_path, string.IsNullOrWhiteSpace(target.Path) ? null : target.Path);
            _stretch.SelectedIndex = Array.IndexOf(Stretches, target.Stretch);
            _alignX.SelectedIndex = Array.IndexOf(Horizontal, target.AlignmentX);
            _alignY.SelectedIndex = Array.IndexOf(Vertical, target.AlignmentY);
        } finally {
            _refreshing = false;
        }
    }
}
