using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Desuwa.CorePlugin.Sources.Directory;
using static Desuwa.CorePlugin.CorePlugin;

namespace Desuwa.CorePlugin.Elements.Folder;

internal static class FolderViewState {
    internal static void Write(FolderViewElement model, JsonObject data) {
        data["path"] = FolderPath(model.Path);
        data["width"] = Dimension(model.Width);
        data["height"] = Dimension(model.Height);
        data["mode"] = EnumName(model.Mode);
        data["iconSize"] = IconSize(model.IconSize);
        data["autoArrange"] = model.AutoArrange;
        data["snapToGrid"] = model.SnapToGrid;
        data["sort"] = EnumName(model.Sort);
        data["descending"] = model.Descending;

        var order = new JsonArray();
        var seen = new HashSet<string>(model.Order.Count, StringComparer.Ordinal);
        foreach (var key in model.Order)
            order.Add(UniqueKey(key, seen));
        data["order"] = order;

        var positions = new JsonObject();
        foreach (var (key, point) in model.Positions)
            positions.Add(Key(key), new JsonArray(Coordinate(point.X), Coordinate(point.Y)));
        data["positions"] = positions;

        var columns = new JsonArray();
        if (model.ColumnWidths.Count != 4)
            throw new JsonException("Expected four folder column widths.");
        foreach (var width in model.ColumnWidths)
            columns.Add(ColumnWidth(width));
        data["columnWidths"] = columns;
    }

    internal static void Read(FolderViewElement model, JsonObject data) {
        model.Path = FolderPath(Required<string>(data, "path"));
        model.Width = Dimension(Optional(data, "width", model.Width));
        model.Height = Dimension(Optional(data, "height", model.Height));
        model.Mode = Choice(data, "mode", model.Mode);
        model.IconSize = IconSize(Optional(data, "iconSize", model.IconSize));
        model.AutoArrange = Optional(data, "autoArrange", model.AutoArrange);
        model.SnapToGrid = Optional(data, "snapToGrid", model.SnapToGrid);
        model.Sort = Choice(data, "sort", model.Sort);
        model.Descending = Optional(data, "descending", model.Descending);

        if (data.TryGetPropertyValue("order", out var orderNode)) {
            if (orderNode is not JsonArray order)
                throw new JsonException("Expected an array of folder item keys.");
            var keys = new string[order.Count];
            var seen = new HashSet<string>(order.Count, StringComparer.Ordinal);
            for (var i = 0; i < keys.Length; i++)
                keys[i] = UniqueKey(order[i]?.GetValue<string>(), seen);
            model.Order = keys;
        }
        if (data.TryGetPropertyValue("positions", out var positionNode)) {
            if (positionNode is not JsonObject positions)
                throw new JsonException("Expected an object of folder item positions.");
            var points = new Dictionary<string, Point>(positions.Count, StringComparer.Ordinal);
            foreach (var (key, node) in positions) {
                if (node is not JsonArray { Count: 2 } xy)
                    throw new JsonException("Expected a folder item position [x, y].");
                points.Add(Key(key), new Point(Coordinate(Number(xy[0])), Coordinate(Number(xy[1]))));
            }
            model.Positions = points;
        }
        if (data.TryGetPropertyValue("columnWidths", out var columnNode)) {
            if (columnNode is not JsonArray { Count: 4 } columns)
                throw new JsonException("Expected four folder column widths.");
            var widths = new double[columns.Count];
            for (var i = 0; i < widths.Length; i++)
                widths[i] = ColumnWidth(Number(columns[i]));
            model.ColumnWidths = widths;
        }
    }

    static T Optional<T>(JsonObject data, string key, T fallback) =>
        data.ContainsKey(key) ? Required<T>(data, key) : fallback;

    static string EnumName<T>(T value) where T : struct, Enum =>
        Enum.GetName(value) ?? throw new JsonException($"Invalid {typeof(T).Name}.");

    static T Choice<T>(JsonObject data, string key, T fallback) where T : struct, Enum {
        if (!data.ContainsKey(key))
            return fallback;
        var name = Required<string>(data, key);
        return Enum.TryParse<T>(name, out var value) && Enum.GetName(value) == name
            ? value : throw new JsonException($"Invalid '{key}'.");
    }

    // A disconnected drive or share is still a valid binding.
    static string FolderPath(string path) => DirectoryWatcher.Normalize(path) is not null
        ? path : throw new JsonException("Expected an absolute folder path.");

    static int IconSize(int value) => value is >= 16 and <= 256
        ? value : throw new JsonException("Expected a desktop icon size between 16 and 256 DIP.");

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
