using System.Collections.ObjectModel;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Sources.Directory;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Folder;

public enum FolderViewMode { Desktop, ExtraLargeIcons, LargeIcons, MediumIcons, SmallIcons, List, Details, Tiles, Content }
public enum FolderSort { Manual, Name, Modified, Type, Size }

public sealed partial class FolderViewElement : Element {
    internal static readonly ModelField<bool> AutoArrangeField = new("autoArrange", "自动排列", false, ShowInInspector: false);
    internal static readonly ModelField<bool> SnapToGridField = new("snapToGrid", "对齐网格", true, ShowInInspector: false);
    internal static readonly ModelField<bool> DescendingField = new("descending", "降序", false, ShowInInspector: false);

    [ObservableProperty] public partial string Path { get; set; } = string.Empty;
    [ObservableProperty] public partial FolderViewMode Mode { get; set; } = FolderViewMode.Desktop;
    [ObservableProperty] public partial int IconSize { get; set; } = 48;
    [ObservableProperty] public partial bool AutoArrange { get; set; }
    [ObservableProperty] public partial bool SnapToGrid { get; set; } = true;
    [ObservableProperty] public partial FolderSort Sort { get; set; } = FolderSort.Manual;
    [ObservableProperty] public partial bool Descending { get; set; }
    [ObservableProperty] public partial IReadOnlyList<string> Order { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyDictionary<string, Point> Positions { get; set; } = ReadOnlyDictionary<string, Point>.Empty;
    [ObservableProperty] public partial IReadOnlyList<double> ColumnWidths { get; set; } = [240, 160, 120, 96];

    // Record the path before its dependent layout values. Restoring a directory
    // must restore its own ordering after the path change clears the other one.
    partial void OnPathChanged(string oldValue, string newValue) {
        if ((Order.Count != 0 || Positions.Count != 0) && !DirectoryWatcher.PathComparer.Equals(
                DirectoryWatcher.Normalize(oldValue), DirectoryWatcher.Normalize(newValue)))
            ResetPositions();
    }

    internal void ResetPositions() {
        Order = [];
        Positions = ReadOnlyDictionary<string, Point>.Empty;
    }
}
