using System.Linq;
using System.Text.Json.Nodes;
using Desuwa.Framework.Driving;
using System;
using System.IO;
using Desuwa.Framework.Plugins;

namespace Desuwa.Services;

// Standalone authoring uses the same registrations, without the desktop shell or hosted services.
internal static class AuthoringPlugins {
    internal static PluginRegistry Load(string workspace, string? trustedPluginDirectory) {
        var loader = new PluginLoader(Path.Combine(workspace, "plugin-data"));
        App.LoadBuiltIns(loader);
        if (trustedPluginDirectory != null) {
            foreach (var result in loader.LoadFromDirectory(trustedPluginDirectory))
                if (result.Status != PluginLoadStatus.Loaded)
                    throw new InvalidOperationException($"{result.PluginId}: {result.Status} {result.Error}");
        }
        return loader.Registry;
    }

    internal static string[] OwnedKeys(ModelRegistration entry) => entry.Children.Select(c => c.Key).ToArray();

    internal static OwnedModel Child(ModelRegistration entry, IDrivable parent, string key) =>
        entry.Children.Single(c => c.Key == key).Get(parent).Single();

    internal static void WriteChild(PluginRegistry registry, ModelRegistration entry, IDrivable parent,
        string key, JsonNode? value) =>
        entry.Children.Single(c => c.Key == key).Read(parent, new DriverStateContext(registry), value?.DeepClone());
}
