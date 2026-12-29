using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using ModelContextProtocol.Protocol;

namespace Desuwa.Services;

internal static class AuthoringResponse {
    // MCP text content is not HTML. Keep Unicode readable and declarations directly copyable.
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) {
        MaxDepth = 256, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static CallToolResult Create(object data, byte[]? png) {
        List<ContentBlock> content = [new TextContentBlock { Text = data as string ?? JsonSerializer.Serialize(data, Json) }];
        if (png != null) content.Add(ImageContentBlock.FromBytes(png, "image/png"));
        return new() { Content = content };
    }
}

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
