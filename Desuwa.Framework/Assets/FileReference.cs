using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Assets;

// A reference is scene state, not an open file or a service. The extension is a
// presentation hint for unmounted elements; only the resolver chooses a path.
public abstract record FileReference {
    private FileReference() { }
    public sealed record External(string Path) : FileReference;
    public sealed record Managed(AssetId AssetId, string Extension) : FileReference;

    public string FileExtension => this is External external
        ? Path.GetExtension(external.Path) : ((Managed)this).Extension;

    /// <summary>Clean node codec used by <see cref="Plugins.Properties.File(FileSlotType)"/>.</summary>
    public static JsonNode? Encode(FileReference? source) => source switch {
        null => null,
        External file => new JsonObject { ["$file"] = file.Path },
        Managed asset => WriteManaged(asset),
        _ => throw new JsonException("Unknown file reference.")
    };

    /// <summary>Clean node codec used by <see cref="Plugins.Properties.File(FileSlotType)"/>.</summary>
    public static FileReference? Decode(JsonNode? node) {
        if (node is null)
            return null;
        if (node is not JsonObject source)
            throw new JsonException("Invalid file reference.");
        if (source.ContainsKey("$asset"))
            return new Managed(AssetId.Read(source)!.Value, RequiredString(source, "extension"));
        if (source.ContainsKey("$file"))
            return ReadExternal(source, "$file");
        throw new JsonException("Invalid file reference.");
    }

    public static FileReference? Read(JsonObject data, string? legacyKey = null, string key = "source") {
        if (!data.TryGetPropertyValue(key, out var node)) {
            if (legacyKey == null || !data.ContainsKey(legacyKey))
                return null;
            var path = RequiredString(data, legacyKey);
            return string.IsNullOrWhiteSpace(path) ? null : new External(path);
        }
        return Decode(node);
    }

    public static void Write(JsonObject data, FileReference? source, string? legacyKey = null, string key = "source") {
        if (legacyKey != null)
            data.Remove(legacyKey);
        data[key] = Encode(source);
    }

    static External ReadExternal(JsonObject source, string key) {
        var path = RequiredString(source, key);
        return !string.IsNullOrWhiteSpace(path) ? new External(path) : throw new JsonException("Empty file path.");
    }

    static string RequiredString(JsonObject data, string key) =>
        data[key] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text : throw new JsonException($"Invalid file reference field '{key}'.");

    static JsonObject WriteManaged(Managed asset) {
        var data = asset.AssetId.Write();
        data["extension"] = asset.Extension;
        return data;
    }
}

public interface IFileResolver {
    string? Resolve(FileReference reference);
    string DisplayName(FileReference reference);
}

public static class FileReferenceExtensions {
    public static string? Resolve(this FileReference? source, IServiceProvider? services) => source switch {
        null => null,
        FileReference.External file => file.Path,
        _ => services?.Get<IFileResolver>()?.Resolve(source)
    };

    public static string DisplayName(this FileReference? source, IServiceProvider? services) => source switch {
        null => string.Empty,
        FileReference.External file => Path.GetFileName(Path.TrimEndingDirectorySeparator(file.Path)),
        _ => services?.Get<IFileResolver>()?.DisplayName(source) ?? "未知素材"
    };
}
