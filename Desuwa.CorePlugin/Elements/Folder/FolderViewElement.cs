using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Desuwa.CorePlugin.Sources.Directory;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Folder;

public enum FolderViewMode {
    [Display(Name = "桌面")] Desktop,
    [Display(Name = "超大图标")] ExtraLargeIcons,
    [Display(Name = "大图标")] LargeIcons,
    [Display(Name = "中等图标")] MediumIcons,
    [Display(Name = "小图标")] SmallIcons,
    [Display(Name = "列表")] List,
    [Display(Name = "详细信息")] Details,
    [Display(Name = "平铺")] Tiles,
    [Display(Name = "内容")] Content
}

public enum FolderSort {
    [Display(Name = "手动排列")] Manual,
    [Display(Name = "名称")] Name,
    [Display(Name = "修改日期")] Modified,
    [Display(Name = "类型")] Type,
    [Display(Name = "大小")] Size
}

[Element("folder-view", "文件夹视图", "文件")]
public sealed partial class FolderViewElement : Element {
    static readonly PropertyType<string> PathType =
        Properties.Text.WithValidator(static p => string.IsNullOrEmpty(p) || DirectoryWatcher.Normalize(p) is not null);

    static readonly PropertyType<IReadOnlyList<string>> OrderType = Properties.Custom(new PropertyCodec<IReadOnlyList<string>>(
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
        }));

    static readonly PropertyType<IReadOnlyDictionary<string, Point>> PositionsType = Properties.Custom(new PropertyCodec<IReadOnlyDictionary<string, Point>>(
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
        }));

    static readonly PropertyType<IReadOnlyList<double>> ColumnWidthsType = Properties.Custom(new PropertyCodec<IReadOnlyList<double>>(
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
        }));

    bool IsDesktopMode => Mode == FolderViewMode.Desktop;
    bool IsSorted => Sort != FolderSort.Manual;

    // Record the path before its dependent layout values. Restoring a directory
    // must restore its own ordering after the path change clears the other one.
    [ModelProperty("path", "文件夹路径", Type = nameof(PathType), ShowInInspector = false)]
    public partial string Path { get; set; } = string.Empty;
    [ModelProperty("mode", "查看方式")]
    public partial FolderViewMode Mode { get; set; } = FolderViewMode.Desktop;
    [ModelProperty("iconSize", "桌面图标大小（DIP）", Min = 16, Max = 256, Unit = "DIP", Visible = nameof(IsDesktopMode))]
    public partial int IconSize { get; set; } = 48;
    [ModelProperty("autoArrange", "自动排列图标", Visible = nameof(IsDesktopMode))]
    public partial bool AutoArrange { get; set; }
    [ModelProperty("snapToGrid", "将图标与网格对齐", Visible = nameof(IsDesktopMode))]
    public partial bool SnapToGrid { get; set; } = true;
    [ModelProperty("sort", "排序方式")]
    public partial FolderSort Sort { get; set; } = FolderSort.Manual;
    [ModelProperty("descending", "降序", Visible = nameof(IsSorted))]
    public partial bool Descending { get; set; }
    [ModelProperty("order", "手动顺序", Type = nameof(OrderType), ShowInInspector = false, Exposable = false)]
    public partial IReadOnlyList<string> Order { get; set; } = [];
    [ModelProperty("positions", "手动位置", Type = nameof(PositionsType), ShowInInspector = false, Exposable = false)]
    public partial IReadOnlyDictionary<string, Point> Positions { get; set; } = ReadOnlyDictionary<string, Point>.Empty;
    [ModelProperty("columnWidths", "列宽", Type = nameof(ColumnWidthsType), ShowInInspector = false, Exposable = false)]
    public partial IReadOnlyList<double> ColumnWidths { get; set; } = [240, 160, 120, 96];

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
