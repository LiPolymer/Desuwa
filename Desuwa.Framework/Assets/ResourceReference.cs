using System.Text.Json;
using System.Text.Json.Nodes;

namespace Desuwa.Framework.Assets;

/// <summary>References never own a cursor, a decoder or a playback timeline.</summary>
public abstract record ResourceReference {
    private protected ResourceReference() { }

    public static JsonNode? EncodePersistent(ResourceReference? reference) => EncodePersistent(reference, null);

    internal static JsonNode? EncodePersistent(ResourceReference? reference, ResourceConstraint? type) => reference switch {
        null or FileReference => FileReference.Encode((FileReference?)reference),
        ResourceCollection collection => collection.EncodeMember(type?.CollectionMember?.Id ?? "*"),
        _ => throw new JsonException("Published resources cannot be persisted. Save the source driver instead.")
    };

    public static ResourceReference? DecodePersistent(JsonNode? node) =>
        node is JsonObject obj && obj.ContainsKey("$collection") ? ResourceCollection.DecodeMember(obj, null) : FileReference.Decode(node);

    /// <summary>Publish once per revision. The immutable snapshot lives exactly as long as its references or readers.</summary>
    public static PublishedResourceReference Publish(ReadOnlySpan<byte> encoded, string name, ResourceMetadata metadata = default) =>
        new(encoded, name, metadata);
}

/// <summary>Runtime-only identity. Each publication is a new revision, even when the display name is reused.</summary>
public sealed record PublishedResourceReference : ResourceReference {
    readonly byte[] _data;
    public ResourceMetadata Metadata { get; }
    public string Name { get; }

    internal PublishedResourceReference(ReadOnlySpan<byte> encoded, string name, ResourceMetadata metadata) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (encoded.IsEmpty) throw new ArgumentException("Empty resource.", nameof(encoded));
        Metadata = metadata with { Size = encoded.Length, Published = true };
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
