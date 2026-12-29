using Desuwa.Framework.Plugins;
using Microsoft.Extensions.Logging;
#if (WithElement)
using DesuwaPlugin.Elements;
#endif
#if (WithSettings)
using DesuwaPlugin.Settings;
#endif
#if (WithHostedService)
using DesuwaPlugin.Services;
#endif

namespace DesuwaPlugin;

public sealed class Plugin : IPlugin {
    public string Id => "desuwa.plugin.template";

    public void Register(PluginBuilder builder) {
        builder.Environment.Logger.LogInformation(
            "Registering Desuwa Plugin Template (API v{ApiVersion}).",
            builder.Environment.ApiVersion);
#if (WithElement)

        builder.Element<SampleElement, SampleElementView>();
#endif
#if (WithSettings)

        builder.SettingsPage("settings", "Desuwa Plugin Template")
            .Placement(SettingsPagePlacement.Plugin)
            .Content(static ctx => new PluginSettingsView(ctx.Environment));
#endif
#if (WithHostedService)

        builder.HostedService<SampleHostedService>();
#endif
    }
}
