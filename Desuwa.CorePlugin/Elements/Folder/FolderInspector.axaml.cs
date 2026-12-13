using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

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
        var (label, path) = mode switch {
            FolderViewMode.Desktop => ("桌面", "M0 0H22V14H12V16H16V18H6V16H10V14H0Z M2 2V12H20V2Z"),
            FolderViewMode.ExtraLargeIcons => ("超大图标", "M0 0H20V14H0Z M2 2V12L8 6L12 10L15 7L18 10V2Z M4 16H16V18H4Z"),
            FolderViewMode.LargeIcons => ("大图标", "M0 0H9V8H0Z M11 0H20V8H11Z M0 10H9V18H0Z M11 10H20V18H11Z"),
            FolderViewMode.MediumIcons => ("中等图标", "M0 0H6V6H0Z M8 0H14V6H8Z M16 0H22V6H16Z M0 9H6V15H0Z M8 9H14V15H8Z M16 9H22V15H16Z"),
            FolderViewMode.SmallIcons => ("小图标", "M0 0h4v4H0Z M6 1h4v2H6Z M12 0h4v4H12Z M18 1h4v2H18Z M0 7h4v4H0Z M6 8h4v2H6Z M12 7h4v4H12Z M18 8h4v2H18Z M0 14h4v4H0Z M6 15h4v2H6Z M12 14h4v4H12Z M18 15h4v2H18Z"),
            FolderViewMode.List => ("列表", "M0 0h4v4H0Z M7 1h15v2H7Z M0 7h4v4H0Z M7 8h15v2H7Z M0 14h4v4H0Z M7 15h15v2H7Z"),
            FolderViewMode.Details => ("详细信息", "M0 0H22V4H0Z M0 7h9v2H0Z M12 7h4v2H12Z M18 7h4v2H18Z M0 11h9v2H0Z M12 11h4v2H12Z M18 11h4v2H18Z M0 15h9v2H0Z M12 15h4v2H12Z M18 15h4v2H18Z"),
            FolderViewMode.Tiles => ("平铺", "M0 0h8v8H0Z M10 1h12v2H10Z M10 5h8v2H10Z M0 10h8v8H0Z M10 11h12v2H10Z M10 15h8v2H10Z"),
            FolderViewMode.Content => ("内容", "M0 0h6v6H0Z M8 0h14v2H8Z M8 4h9v2H8Z M0 8H22V10H0Z M0 12h6v6H0Z M8 12h14v2H8Z M8 16h9v2H8Z"),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        var tile = new StackPanel {
            Spacing = 3,
            Children = {
                new FAPathIcon { Data = Geometry.Parse(path), Width = 22, Height = 18, Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center }
            }
        };
        AutomationProperties.SetName(tile, label);
        return tile;
    }
}
