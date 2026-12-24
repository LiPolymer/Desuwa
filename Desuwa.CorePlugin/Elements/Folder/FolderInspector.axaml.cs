using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Elements.Folder;

public partial class FolderInspector : UserControl, IInspector<FolderViewElement> {
    static readonly FolderViewMode[] ViewModes = Enum.GetValues<FolderViewMode>();
    static readonly FolderSort[] Sorts = Enum.GetValues<FolderSort>();
    static readonly bool[] Directions = [false, true];
    FolderViewElement? _target;
    CancellationToken _lifetime;

    public FolderInspector() {
        InitializeComponent();
        Modes.ItemTemplate = new FuncDataTemplate<FolderViewMode>(static (mode, _) => ModeTile(mode));
        Modes.ItemsSource = ViewModes;
        SortBy.ItemTemplate = new FuncDataTemplate<FolderSort>(static (sort, _) => new TextBlock {
            Text = sort switch {
                FolderSort.Manual => "手动排列",
                FolderSort.Name => "名称",
                FolderSort.Modified => "修改日期",
                FolderSort.Type => "类型",
                FolderSort.Size => "大小",
                _ => throw new ArgumentOutOfRangeException(nameof(sort))
            }
        });
        SortBy.ItemsSource = Sorts;
        Direction.ItemTemplate = new FuncDataTemplate<bool>(static (descending, _) => new TextBlock {
            Text = descending ? "降序" : "升序"
        });
        Direction.ItemsSource = Directions;
        Reset.Click += (_, _) => _target?.ResetPositions();
        Browse.Click += async (_, _) => {
            if (_target is not { } target || TopLevel.GetTopLevel(this) is not { } owner)
                return;
            var lifetime = _lifetime;
            var path = await PickFolder(owner);
            if (path is not null && !lifetime.IsCancellationRequested && target == _target)
                target.Path = path;
        };
    }

    internal static async Task<string?> PickFolder(TopLevel owner) {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions {
            Title = "选择文件夹", AllowMultiple = false
        });
        using var folder = folders.FirstOrDefault();
        return folder?.TryGetLocalPath();
    }

    public void Mount(FolderViewElement target, InspectorContext context) {
        FieldHost.Identify(Direction, target, FolderViewElement.DescendingField.Id);
        FieldHost.Identify(AutoArrangeBox, target, FolderViewElement.AutoArrangeField.Id);
        FieldHost.Identify(SnapToGridBox, target, FolderViewElement.SnapToGridField.Id);
        _target = target;
        _lifetime = context.Lifetime;
        target.PropertyChanged += OnChanged;
        UpdateAvailability(target);
    }

    public void Unmount() {
        if (_target is not null)
            _target.PropertyChanged -= OnChanged;
        _target = null;
        DataContext = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(FolderViewElement.Mode) or nameof(FolderViewElement.Sort)
                or nameof(FolderViewElement.Order) or nameof(FolderViewElement.Positions))
            UpdateAvailability((FolderViewElement)sender!);
    }

    void UpdateAvailability(FolderViewElement target) {
        var manual = target.Sort == FolderSort.Manual;
        Direction.IsEnabled = !manual;
        DesktopSettings.IsVisible = target.Mode == FolderViewMode.Desktop;
        ManualSettings.IsVisible = manual;
        SortHint.IsVisible = !manual;
        Reset.IsEnabled = target.Order.Count != 0 || target.Positions.Count != 0;
    }

    static StackPanel ModeTile(FolderViewMode mode) {
        var (label, symbol) = mode switch {
            FolderViewMode.Desktop => ("桌面", Icon.Desktop),
            FolderViewMode.ExtraLargeIcons => ("超大图标", Icon.Image),
            FolderViewMode.LargeIcons => ("大图标", Icon.Grid),
            FolderViewMode.MediumIcons => ("中等图标", Icon.Grid),
            FolderViewMode.SmallIcons => ("小图标", Icon.Grid),
            FolderViewMode.List => ("列表", Icon.List),
            FolderViewMode.Details => ("详细信息", Icon.Table),
            FolderViewMode.Tiles => ("平铺", Icon.LayoutColumnTwo),
            FolderViewMode.Content => ("内容", Icon.ImageAltText),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        // Keep the tile height stable; the same grid at three sizes conveys density.
        double size = mode switch {
            FolderViewMode.MediumIcons => 15,
            FolderViewMode.SmallIcons => 12,
            _ => 18
        };
        var tile = new StackPanel {
            Spacing = 3,
            Children = {
                new FluentIcon { Icon = symbol, FontSize = size, Width = 22, Height = 18,
                    HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false },
                new TextBlock { Text = label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center }
            }
        };
        AutomationProperties.SetName(tile, label);
        return tile;
    }
}
