using System.Text.Json;
using System.Text.Json.Nodes;

namespace Desuwa.Framework.Assets;

// A reference is scene state, not an open file or a service. The extension is a
// presentation hint for unmounted elements; only the resolver chooses a path.
public abstract record FileReference {
    private FileReference() { }
    public sealed record External(string Path) : FileReference;
    public sealed record Managed(Guid AssetId, string Extension) : FileReference;

    public string FileExtension => this is External external
        ? Path.GetExtension(external.Path) : ((Managed)this).Extension;

    public static FileReference? Read(JsonObject data, string? legacyKey = null, string key = "source") {
        if (!data.TryGetPropertyValue(key, out var node)) {
            if (legacyKey == null)
                return null;
            var path = RequiredString(data, legacyKey);
            return string.IsNullOrWhiteSpace(path) ? null : new External(path);
        }
        if (node is null)
            return null;
        if (node is not JsonObject source)
            throw new JsonException("Invalid file reference.");
        switch (RequiredString(source, "type")) {
            case "external":
                var path = RequiredString(source, "path");
                if (!string.IsNullOrWhiteSpace(path))
                    return new External(path);
                break;
            case "managed":
                if (Guid.TryParse(RequiredString(source, "assetId"), out var id) && id != Guid.Empty)
                    return new Managed(id, RequiredString(source, "extension"));
                break;
        }
        throw new JsonException("Invalid file reference.");
    }

    static string RequiredString(JsonObject data, string key) =>
        data[key] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text : throw new JsonException($"Invalid file reference field '{key}'.");

    public static void Write(JsonObject data, FileReference? source, string? legacyKey = null, string key = "source") {
        if (legacyKey != null)
            data.Remove(legacyKey);
        data[key] = source switch {
            null => null,
            External file => new JsonObject { ["type"] = "external", ["path"] = file.Path },
            Managed asset => new JsonObject {
                ["type"] = "managed", ["assetId"] = asset.AssetId.ToString("D"), ["extension"] = asset.Extension
            },
            _ => throw new JsonException("Unknown file reference.")
        };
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
        _ => (services?.GetService(typeof(IFileResolver)) as IFileResolver)?.Resolve(source)
    };

    public static string DisplayName(this FileReference? source, IServiceProvider? services) => source switch {
        null => string.Empty,
        FileReference.External file => Path.GetFileName(Path.TrimEndingDirectorySeparator(file.Path)),
        _ => (services?.GetService(typeof(IFileResolver)) as IFileResolver)?.DisplayName(source) ?? "未知素材"
    };
}
