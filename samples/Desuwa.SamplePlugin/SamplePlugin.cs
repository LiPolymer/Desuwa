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
        builder.SettingsPage("settings", "Sample Greeting")
            .Placement(SettingsPagePlacement.Plugin)
            .Content(static ctx => {
                var env = ctx.Environment;
                var cfg = env?.LoadConfig<SampleConfig>() ?? new SampleConfig();
                var box = new TextBox { Text = cfg.DefaultGreeting, PlaceholderText = "默认问候语" };
                var status = new TextBlock { FontSize = 12, Opacity = 0.75 };
                var save = new Button { Content = "保存配置" };
                save.Click += (_, _) => {
                    cfg.DefaultGreeting = box.Text ?? "";
                    env?.SaveConfig(cfg);
                    status.Text = "已保存到插件数据目录。";
                };
                return new StackPanel {
                    Spacing = 8,
                    Children = {
                        new TextBlock { Text = "Sample Greeting Plugin 设置", FontSize = 15 },
                        new TextBlock { Text = $"框架 API 版本：v{PluginApiVersion.Current}", Opacity = 0.75 },
                        box,
                        save,
                        status
                    }
                };
            });
    }

    sealed class SampleConfig {
        public string DefaultGreeting { get; set; } = "Hello from Desuwa!";
    }
}
