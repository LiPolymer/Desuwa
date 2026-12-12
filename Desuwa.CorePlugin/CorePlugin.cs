using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin;

public sealed class CorePlugin : IPlugin {
    public string Id => "desuwa.core";

    public void Register(PluginBuilder builder) {
        builder.Element<ContainerElement>("container");
        builder.Arrangement<FreeArrangement>("free");
    }
}
