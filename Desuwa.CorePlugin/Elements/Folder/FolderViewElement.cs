using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Sources.Directory;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Folder;

public enum FolderViewMode { Desktop, ExtraLargeIcons, LargeIcons, MediumIcons, SmallIcons, List, Details, Tiles, Content }
public enum FolderSort { Manual, Name, Modified, Type, Size }

[Element("folder-view", "文件夹视图", "文件")]
public sealed partial class FolderViewElement : Element {
    internal static readonly ModelField<string> PathField = new(
        "path", "文件夹路径",
        Properties.Text.WithValidator(static p => string.IsNullOrEmpty(p) || DirectoryWatcher.Normalize(p) is not null),
        string.Empty,
        showInInspector: false);

    internal static readonly ModelField<FolderViewMode> ModeField = new(
        "mode", "查看方式",
        Properties.Enum(
            (FolderViewMode.Desktop, "桌面"),
            (FolderViewMode.ExtraLargeIcons, "超大图标"),
            (FolderViewMode.LargeIcons, "大图标"),
            (FolderViewMode.MediumIcons, "中等图标"),
            (FolderViewMode.SmallIcons, "小图标"),
            (FolderViewMode.List, "列表"),
            (FolderViewMode.Details, "详细信息"),
            (FolderViewMode.Tiles, "平铺"),
            (FolderViewMode.Content, "内容")),
        FolderViewMode.Desktop);

    internal static readonly ModelField<int> IconSizeField = new(
        "iconSize", "桌面图标大小（DIP）",
        Properties.Integer.WithRange(16, 256).WithUnit("DIP"),
        48);

    internal static readonly ModelField<bool> AutoArrangeField = new(
        "autoArrange", "自动排列图标", Properties.Boolean, false);

    internal static readonly ModelField<bool> SnapToGridField = new(
        "snapToGrid", "将图标与网格对齐", Properties.Boolean, true);

    internal static readonly ModelField<FolderSort> SortField = new(
        "sort", "排序方式",
        Properties.Enum(
            (FolderSort.Manual, "手动排列"),
            (FolderSort.Name, "名称"),
            (FolderSort.Modified, "修改日期"),
            (FolderSort.Type, "类型"),
            (FolderSort.Size, "大小")),
        FolderSort.Manual);

    internal static readonly ModelField<bool> DescendingField = new(
        "descending", "降序", Properties.Boolean, false);

    internal static readonly ModelField<IReadOnlyList<string>> OrderField = new(
        "order", "手动顺序",
        Properties.Custom(new PropertyCodec<IReadOnlyList<string>>(
            static order => {
                var array = new JsonArray();
                var seen = new HashSet<string>(order.Count, StringComparer.Ordinal);
                foreach (var key in order)
                    array.Add(UniqueKey(key, seen));
                return array;
            },
            static node => {
                if (node is not JsonArray array)
                    throw new JsonException("Expected an array of folder item keys.");
                var keys = new string[array.Count];
                var seen = new HashSet<string>(array.Count, StringComparer.Ordinal);
                for (var i = 0; i < keys.Length; i++)
                    keys[i] = UniqueKey(array[i]?.GetValue<string>(), seen);
                return keys;
            })),
        [],
        showInInspector: false,
        exposable: false);

    internal static readonly ModelField<IReadOnlyDictionary<string, Point>> PositionsField = new(
        "positions", "手动位置",
        Properties.Custom(new PropertyCodec<IReadOnlyDictionary<string, Point>>(
            static positions => {
                var obj = new JsonObject();
                foreach (var (key, point) in positions)
                    obj.Add(Key(key), new JsonArray(Coordinate(point.X), Coordinate(point.Y)));
                return obj;
            },
            static node => {
                if (node is not JsonObject obj)
                    throw new JsonException("Expected an object of folder item positions.");
                var points = new Dictionary<string, Point>(obj.Count, StringComparer.Ordinal);
                foreach (var (key, item) in obj) {
                    if (item is not JsonArray { Count: 2 } xy)
                        throw new JsonException("Expected a folder item position [x, y].");
                    points.Add(Key(key), new Point(Coordinate(Number(xy[0])), Coordinate(Number(xy[1]))));
                }
                return points;
            })),
        ReadOnlyDictionary<string, Point>.Empty,
        showInInspector: false,
        exposable: false);

    internal static readonly ModelField<IReadOnlyList<double>> ColumnWidthsField = new(
        "columnWidths", "列宽",
        Properties.Custom(new PropertyCodec<IReadOnlyList<double>>(
            static widths => {
                if (widths.Count != 4)
                    throw new JsonException("Expected four folder column widths.");
                var array = new JsonArray();
                foreach (var w in widths)
                    array.Add(ColumnWidth(w));
                return array;
            },
            static node => {
                if (node is not JsonArray { Count: 4 } array)
                    throw new JsonException("Expected four folder column widths.");
                var widths = new double[4];
                for (var i = 0; i < 4; i++)
                    widths[i] = ColumnWidth(Number(array[i]));
                return widths;
            })),
        [240, 160, 120, 96],
        showInInspector: false,
        exposable: false);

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

    static string Key(string? key) => !string.IsNullOrWhiteSpace(key)
        ? key : throw new JsonException("Expected a nonempty folder item key.");

    static string UniqueKey(string? key, HashSet<string> seen) => seen.Add(Key(key))
        ? key! : throw new JsonException("Duplicate folder item in manual order.");

    static double Number(JsonNode? node) {
        if (node is JsonValue value) {
            if (value.TryGetValue<double>(out var number))
                return number;
            if (value.TryGetValue<int>(out var integer))
                return integer;
        }
        throw new JsonException("Expected a number.");
    }

    static double Coordinate(double value) => double.IsFinite(value)
        ? value : throw new JsonException("Expected a finite folder item coordinate.");

    static double ColumnWidth(double value) => value is >= 64 and <= 16384
        ? value : throw new JsonException("Expected a folder column width between 64 and 16384 DIP.");
}
