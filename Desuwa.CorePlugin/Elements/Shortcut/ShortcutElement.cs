using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements.Shortcut;

public enum ShortcutLayout { Vertical, Horizontal, IconOnly }

public sealed partial class ShortcutElement : Element, ITextElement {
    internal const int MinIconSize = 16;
    internal const int MaxIconSize = 128;

    [ObservableProperty] public partial string Target { get; set; } = string.Empty;
    [ObservableProperty] public partial string Label { get; set; } = string.Empty;
    [ObservableProperty] public partial int IconSize { get; set; } = 40;
    [ObservableProperty] public partial ShortcutLayout Layout { get; set; } = ShortcutLayout.Vertical;

    internal static bool IsWebUrl(string target) =>
        Uri.TryCreate(target.Trim(), UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https";

    internal string ResolveLabel() {
        if (!string.IsNullOrWhiteSpace(Label))
            return Label.Trim();
        var target = Target.Trim();
        if (string.IsNullOrEmpty(target))
            return "快捷方式";
        if (IsWebUrl(target) && Uri.TryCreate(target, UriKind.Absolute, out var uri))
            return string.IsNullOrEmpty(uri.Host) ? target : uri.Host;
        var trimmed = Path.TrimEndingDirectorySeparator(target);
        var name = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(name))
            return target;
        var ext = Path.GetExtension(name);
        return ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".url", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(name)
            : name;
    }
}

internal static class ShortcutState {
    internal static void Write(ShortcutElement shortcut, JsonObject data) {
        data["target"] = shortcut.Target ?? string.Empty;
        data["label"] = shortcut.Label ?? string.Empty;
        data["iconSize"] = ValidateIconSize(shortcut.IconSize);
        data["layout"] = shortcut.Layout switch {
            ShortcutLayout.Vertical => "vertical",
            ShortcutLayout.Horizontal => "horizontal",
            ShortcutLayout.IconOnly => "icon-only",
            _ => throw new JsonException("Invalid shortcut layout.")
        };
    }

    internal static void Read(ShortcutElement shortcut, JsonObject data) {
        var target = CorePlugin.Required<string>(data, "target");
        var label = CorePlugin.Required<string>(data, "label");
        var iconSize = ValidateIconSize(CorePlugin.Required<int>(data, "iconSize"));
        var layout = CorePlugin.Required<string>(data, "layout") switch {
            "vertical" => ShortcutLayout.Vertical,
            "horizontal" => ShortcutLayout.Horizontal,
            "icon-only" => ShortcutLayout.IconOnly,
            _ => throw new JsonException("Invalid shortcut layout.")
        };

        shortcut.Target = target;
        shortcut.Label = label;
        shortcut.IconSize = iconSize;
        shortcut.Layout = layout;
    }

    static int ValidateIconSize(int value) =>
        value is >= ShortcutElement.MinIconSize and <= ShortcutElement.MaxIconSize
            ? value
            : throw new JsonException($"Expected 'iconSize' between {ShortcutElement.MinIconSize} and {ShortcutElement.MaxIconSize}.");
}
