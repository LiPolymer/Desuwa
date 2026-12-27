using Desuwa.Framework.Plugins;

namespace Desuwa.SamplePlugin;

public sealed class SamplePlugin : IPlugin {
    public string Id => "desuwa.sample";

    public void Register(PluginBuilder builder) {
        _ = builder.Environment.ApiVersion;
        builder.Element<GreetingBannerElement, GreetingBannerView>();
    }
}
