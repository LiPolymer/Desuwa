using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Desuwa.CorePlugin.Elements.Folder;
using Desuwa.Framework.Editing;
using Desuwa.CorePlugin.Controls;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.Shortcut;

public sealed class ShortcutInspector : UserControl, IInspector<ShortcutElement> {
    static readonly ShortcutLayout[] Layouts = [ShortcutLayout.Vertical, ShortcutLayout.Horizontal, ShortcutLayout.IconOnly];
    static readonly string[] LayoutLabels = ["图标在上", "图标在左", "仅图标"];

    readonly TextBox _targetBox = new() { PlaceholderText = "本地路径或 https:// 网址" };
    readonly Button _pickFile = new() { Content = "选择文件…", HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly Button _pickFolder = new() { Content = "选择文件夹…", HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly TextBox _labelBox = new() { PlaceholderText = "留空则自动读取名称" };
    readonly FANumberBox _iconSize = new() {
        Header = "图标大小（DIP）", Minimum = ShortcutElement.MinIconSize, Maximum = ShortcutElement.MaxIconSize,
        SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact,
        MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch
    };
    readonly ComboBox _layout = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = LayoutLabels };
    ShortcutElement? _target;
    CancellationToken _lifetime;
    bool _refreshing;

    ShortcutElement? Editing => _refreshing ? null : _target;

    public ShortcutInspector() {
        AutomationProperties.SetName(_targetBox, "目标路径或网址");
        AutomationProperties.SetName(_labelBox, "显示名称");
        AutomationProperties.SetName(_iconSize, "图标大小（DIP）");
        AutomationProperties.SetName(_layout, "排列方式");

        _targetBox.TextChanged += (_, _) => {
            if (Editing is { } target)
                target.Target = _targetBox.Text ?? string.Empty;
        };
        _labelBox.TextChanged += (_, _) => {
            if (Editing is { } target)
                target.Label = _labelBox.Text ?? string.Empty;
        };
        _iconSize.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue is >= ShortcutElement.MinIconSize and <= ShortcutElement.MaxIconSize)
                target.IconSize = (int)Math.Round(e.NewValue);
            else
                Refresh(target);
        };
        _layout.SelectionChanged += (_, _) => {
            if (Editing is { } target && _layout.SelectedIndex >= 0)
                target.Layout = Layouts[_layout.SelectedIndex];
        };

        _pickFile.Click += async (_, _) => {
            if (_target is not { } target || TopLevel.GetTopLevel(this) is not { } owner)
                return;
            var lifetime = _lifetime;
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                Title = "选择文件或应用", AllowMultiple = false
            });
            using var file = files.FirstOrDefault();
            if (file?.TryGetLocalPath() is { } path && !lifetime.IsCancellationRequested && target == _target)
                target.Target = path;
        };
        _pickFolder.Click += async (_, _) => {
            if (_target is not { } target || TopLevel.GetTopLevel(this) is not { } owner)
                return;
            var lifetime = _lifetime;
            var path = await FolderInspector.PickFolder(owner);
            if (path is not null && !lifetime.IsCancellationRequested && target == _target)
                target.Target = path;
        };

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                Field("目标路径或网址", _targetBox),
                new UniformGrid { Columns = 2, ColumnSpacing = 8, Children = { _pickFile, _pickFolder } },
                Field("显示名称", _labelBox),
                InspectorFieldPair.Create(_iconSize, _layout, secondLabel: "排列方式")
            }
        };
    }

    static StackPanel Field(string label, Control control) => new() {
        Spacing = 4, Children = { new TextBlock { Text = label }, control }
    };

    public void Mount(ShortcutElement target, InspectorContext context) {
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

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((ShortcutElement)sender!);

    void Refresh(ShortcutElement target) {
        _refreshing = true;
        try {
            if (_targetBox.Text != target.Target)
                _targetBox.Text = target.Target;
            if (_labelBox.Text != target.Label)
                _labelBox.Text = target.Label;
            _iconSize.Value = target.IconSize;
            _layout.SelectedIndex = Array.IndexOf(Layouts, target.Layout);
        } finally {
            _refreshing = false;
        }
    }
}
