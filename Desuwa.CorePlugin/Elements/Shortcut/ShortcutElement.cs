using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Shortcut;

public enum ShortcutLayout { Vertical, Horizontal, IconOnly }

public sealed partial class ShortcutElement : Element, ITextElement {
    internal const int MinIconSize = 16;
    internal const int MaxIconSize = 128;

    internal static readonly ModelField<string> TargetField = new(
        "target", "目标路径或网址", Properties.Text.WithPlaceholder("本地路径或 https:// 网址"), string.Empty);
    internal static readonly ModelField<string> LabelField = new(
        "label", "显示名称", Properties.Text.WithPlaceholder("留空则自动读取名称"), string.Empty);
    internal static readonly ModelField<int> IconSizeField = new(
        "iconSize", "图标大小（DIP）", Properties.Integer.WithRange(MinIconSize, MaxIconSize).WithUnit("DIP"), 40);
    internal static readonly ModelField<ShortcutLayout> LayoutField = new(
        "layout", "排列方式",
        Properties.Enum(
            (ShortcutLayout.Vertical, "图标在上"),
            (ShortcutLayout.Horizontal, "图标在左"),
            (ShortcutLayout.IconOnly, "仅图标")),
        ShortcutLayout.Vertical);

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
