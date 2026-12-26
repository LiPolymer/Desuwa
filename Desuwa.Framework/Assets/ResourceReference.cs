using System.Text.Json;
using System.Text.Json.Nodes;

namespace Desuwa.Framework.Assets;

/// <summary>Stable content identity, independent of storage and playback. Plugins may define their own keys.</summary>
public sealed record ResourceType {
    public string Id { get; }
    public ResourceType(string id) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
    }

    public static ResourceType Image { get; } = new("image");
    public static ResourceType Video { get; } = new("video");
    public static ResourceType Audio { get; } = new("audio");
}

/// <summary>References never own a cursor, a decoder or a playback timeline.</summary>
public abstract record ResourceReference {
    private protected ResourceReference() { }

    internal static JsonNode? EncodePersistent(ResourceReference? reference) =>
        reference is null or FileReference ? FileReference.Encode((FileReference?)reference)
            : throw new JsonException("Published resources cannot be persisted. Save the source driver instead.");

    /// <summary>Publish once per revision. The immutable snapshot lives exactly as long as its references or readers.</summary>
    public static PublishedResourceReference Publish(ResourceType type, ReadOnlySpan<byte> encoded, string name) =>
        new(type, encoded, name);
}

/// <summary>Runtime-only identity. Each publication is a new revision, even when the display name is reused.</summary>
public sealed record PublishedResourceReference : ResourceReference {
    readonly byte[] _data;
    public ResourceType Type { get; }
    public string Name { get; }

    internal PublishedResourceReference(ResourceType type, ReadOnlySpan<byte> encoded, string name) {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (encoded.IsEmpty) throw new ArgumentException("Empty resource.", nameof(encoded));
        Type = type;
        Name = name;
        _data = encoded.ToArray();
    }

    internal Stream OpenRead() => new MemoryStream(_data, writable: false);
}

public static class ResourceResolver {
    /// <summary>Resolve managed paths on the caller's thread. Open a fresh stream per consumer, on a worker.</summary>
    public static Func<Stream>? ResolveReader(this ResourceReference? reference, IServiceProvider? services) => reference switch {
        PublishedResourceReference published => published.OpenRead,
        FileReference file when file.Resolve(services) is { Length: > 0 } path =>
            () => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete),
        _ => null
    };
}
