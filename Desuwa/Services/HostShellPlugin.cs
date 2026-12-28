using Microsoft.Extensions.Logging;
using Desuwa.Framework.Plugins;
using Desuwa.ViewModels;
using Desuwa.Views;
using Desuwa.Views.Settings;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Services;

/// <summary>
/// Registers Desuwa's built-in main-window pages through the exact same <see cref="PluginBuilder.Page"/> API
/// exposed to third-party plugins.
/// </summary>
internal sealed class HostShellPlugin(ILoggerFactory loggerFactory, IExperienceSettings experience) : IPlugin {
    public const string PluginId = "desuwa.host";
    public const string GalleryPageId = PluginId + ":gallery";
    public const string AssetsPageId = PluginId + ":assets";
    public const string PluginsPageId = PluginId + ":plugins";
    public const string DiagnosticsPageId = PluginId + ":diagnostics";
    public const string SettingsPageId = PluginId + ":settings";
    public const string GeneralSettingsId = PluginId + ":general";
    public const string DisplaysSettingsId = PluginId + ":displays";
    public const string AdvancedSettingsId = PluginId + ":advanced";
    public const string AboutSettingsId = PluginId + ":about";

    public string Id => PluginId;

    public void Register(PluginBuilder builder) {
        builder.ServiceInstance(loggerFactory);
        builder.ServiceInstance(experience);
        builder.Page("gallery", "壁纸库")
            .Placement(PagePlacement.Primary, order: 10)
            .Icon(static selected => MakeIcon(Icon.ImageMultiple, selected))
            .Content(static ctx => new GalleryPage { DataContext = ((MainViewModel)ctx.Owner.DataContext!).Gallery });

        builder.Page("assets", "素材库")
            .Placement(PagePlacement.Primary, order: 20)
            .Icon(static selected => MakeIcon(Icon.Collections, selected))
            .Content(static ctx => new AssetPage { DataContext = ((MainViewModel)ctx.Owner.DataContext!).Assets });

        builder.Page("plugins", "插件")
            .Placement(PagePlacement.Footer, order: 10)
            .Icon(static selected => MakeIcon(Icon.PlugConnected, selected))
            .Content(static ctx => new PluginsPage(ctx) { DataContext = ((MainViewModel)ctx.Owner.DataContext!).Plugins });

        builder.Page("diagnostics", "运行诊断")
            .Placement(PagePlacement.Footer, order: 20)
            .Icon(static selected => MakeIcon(Icon.DesktopPulse, selected))
            .Content(static ctx => new DiagnosticsPage { DataContext = ((MainViewModel)ctx.Owner.DataContext!).Diagnostics });

        builder.Page("settings", "设置")
            .Placement(PagePlacement.Footer, order: 30)
            .Icon(static selected => MakeIcon(Icon.Settings, selected))
            .Content(static ctx => new SettingsPage(ctx) { DataContext = ((MainViewModel)ctx.Owner.DataContext!).Settings });

        builder.SettingsPage("general", "常规与外观")
            .Placement(SettingsPagePlacement.Primary, order: 10)
            .Icon(static selected => MakeIcon(Icon.Color, selected))
            .Content(static ctx => new GeneralSettingsView { DataContext = ((MainViewModel)ctx.Owner.DataContext!).Settings });

        builder.SettingsPage("displays", "显示器与性能")
            .Placement(SettingsPagePlacement.Primary, order: 20)
            .Icon(static selected => MakeIcon(Icon.Desktop, selected))
            .Content(static ctx => new DisplaysSettingsView { DataContext = ((MainViewModel)ctx.Owner.DataContext!).Settings });

        builder.SettingsPage("advanced", "高级与开发者")
            .Placement(SettingsPagePlacement.Primary, order: 30)
            .Icon(static selected => MakeIcon(Icon.Code, selected))
            .Content(static ctx => new AdvancedSettingsView { DataContext = ((MainViewModel)ctx.Owner.DataContext!).Settings });

        builder.SettingsPage("about", "关于")
            .Placement(SettingsPagePlacement.Footer, order: 100)
            .Icon(static selected => MakeIcon(Icon.Info, selected))
            .Content(static ctx => new AboutSettingsView { DataContext = ((MainViewModel)ctx.Owner.DataContext!).Settings });
    }

    static FluentIcon MakeIcon(Icon icon, bool selected) => new() {
        Icon = icon,
        IconSize = IconSize.Size20,
        IconVariant = selected ? IconVariant.Filled : IconVariant.Regular
    };
}
