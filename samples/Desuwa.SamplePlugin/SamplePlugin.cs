using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Plugins;
using Microsoft.Extensions.Logging;

namespace Desuwa.SamplePlugin;

public sealed class SamplePlugin : IPlugin {
    public string Id => "desuwa.sample";

    public void Register(PluginBuilder builder) {
        builder.Environment.Logger.LogInformation("Registering Sample Greeting Plugin (API v{ApiVersion}).", builder.Environment.ApiVersion);
        builder.Element<GreetingBannerElement, GreetingBannerView>();
        builder.Page("overview", "示例面板")
            .Placement(PagePlacement.Primary, order: 120)
            .Content(static ctx => new StackPanel {
                Margin = new Thickness(32, 24),
                Spacing = 8,
                Children = {
                    new TextBlock { Text = "Sample Greeting Plugin", FontSize = 24 },
                    new TextBlock { Text = $"已注册页面数：{ctx.Registry.Pages.Count}" }
                }
            });
        builder.Settings(static ctx => new StackPanel {
            Spacing = 6,
            Children = {
                new TextBlock { Text = "Sample Greeting Plugin 设置", FontSize = 15 },
                new TextBlock { Text = $"框架 API 版本：v{PluginApiVersion.Current}" }
            }
        });
    }
}
