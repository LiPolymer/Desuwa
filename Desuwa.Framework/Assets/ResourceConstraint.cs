using System.Collections.Immutable;
using Avalonia.Platform.Storage;

namespace Desuwa.Framework.Assets;

public enum ConstraintResult { Unknown, Accepted, Rejected }
public enum ResourceCompatibility { Conditional, Guaranteed, Incompatible }

/// <summary>Facts, not a classification. Missing facts are distinct from a known negative.</summary>
public readonly record struct ResourceMetadata(string? Extension = null, long? Size = null,
    int? Width = null, int? Height = null, TimeSpan? Duration = null,
    ImmutableHashSet<string>? Capabilities = null, ImmutableHashSet<string>? Traits = null, bool Published = false, bool IsCollection = false) {
    public ConstraintResult Has(string capability) => Capabilities == null ? ConstraintResult.Unknown :
        Capabilities.Contains(capability) ? ConstraintResult.Accepted : ConstraintResult.Rejected;

    public static ResourceMetadata Describe(ResourceReference reference) => reference switch {
        PublishedResourceReference snapshot => snapshot.Metadata,
        FileReference file => new(file.FileExtension),
        ResourceCollection => new(IsCollection: true),
        _ => throw new ArgumentException(nameof(reference))
    };
}

public readonly record struct ResourceProbe(string? Path, Func<Stream> OpenRead);
public delegate ValueTask<ResourceMetadata> MetadataProbe(ResourceProbe source, ResourceMetadata facts, CancellationToken token);

/// <summary>Predicates run synchronously on cached facts. Only probes may perform I/O.</summary>
public sealed class ResourceConstraint : IEquatable<ResourceConstraint> {
    readonly Func<ResourceMetadata, ConstraintResult> _evaluate;
    readonly MetadataProbe? _probe;
    readonly Func<string, CancellationToken, Task>? _validate;
    readonly ResourceConstraint? _left, _right;
    readonly char _operation;
    ImmutableHashSet<string>? ExtensionsSet { get; init; }
    bool UsesPublishedTrait { get; init; }
    bool AcceptsPublications { get; init; } = true;
    public ResourceConstraint? Member { get; private init; }
    const string CollectionPrefix = "collection:";
    const string Alternative = "+" + CollectionPrefix;
    // Member denotes a collection-only slot. A mixed slot also accepts individual files.
    public ResourceConstraint? CollectionMember => Member ?? _alternative;
    readonly ResourceConstraint? _alternative;

    public ResourceConstraint WithCollection(ResourceConstraint member, string name) {
        if (CollectionMember != null || member.CollectionMember != null)
            throw new ArgumentException("Expected two leaf constraints.");
        return new ResourceConstraint(this, member, name);
    }

    ResourceConstraint(ResourceConstraint files, ResourceConstraint member, string name)
        : this(files.Id + Alternative + member.Id, name, files._evaluate, files._probe, files.Files.Filter, files._validate) {
        _alternative = member;
        _left = files;
        _right = CollectionOf(member);
        _operation = '|';
    }
    public static ResourceConstraint CollectionOf(ResourceConstraint member) {
        ArgumentNullException.ThrowIfNull(member);
        if (member.CollectionMember != null) throw new ArgumentException("Collections resolve to leaf resources.", nameof(member));
        return member.CollectionType;
    }
    ResourceConstraint CollectionType => field ??= new ResourceConstraint(CollectionPrefix + Id, Name + "集合",
        static facts => facts.IsCollection ? ConstraintResult.Accepted : ConstraintResult.Rejected) { Member = this };

    public string Id { get; }
    public string Name { get; }
    public FileSlotType Files { get; }
    internal FileSlotType FolderSlot { get => field ??= new(Name, Files); }

    public ResourceConstraint(string id, string name, Func<ResourceMetadata, ConstraintResult> evaluate,
        MetadataProbe? probe = null, FilePickerFileType? filter = null,
        Func<string, CancellationToken, Task>? validate = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(evaluate);
        Id = id;
        Name = name;
        _evaluate = evaluate;
        _probe = probe;
        _validate = validate;
        Files = new FileSlotType(name, filter ?? FilePickerFileTypes.All,
            path => Evaluate(new(Path.GetExtension(path))) != ConstraintResult.Rejected, ValidateFileAsync) { Constraint = this };
    }

    // Only the stable key travels in a scene. An unavailable plugin must not make the scene unreadable.
    internal static ResourceConstraint Unresolved(string id) {
        int split = id.IndexOf(Alternative, StringComparison.Ordinal);
        if (split > 0) return new ResourceConstraint(Unresolved(id[..split]), Unresolved(id[(split + Alternative.Length)..]), id) { IsUnresolved = true };
        var member = id.StartsWith(CollectionPrefix, StringComparison.Ordinal) ? id[CollectionPrefix.Length..] : null;
        return new(id, id, static _ => ConstraintResult.Unknown) {
            IsUnresolved = true, Member = member == null ? null : new ResourceConstraint(member, member, static _ => ConstraintResult.Unknown) { IsUnresolved = true }
        };
    }
    internal bool IsUnresolved { get; private init; }
    public bool Equals(ResourceConstraint? other) => other != null && Id == other.Id;
    public override bool Equals(object? obj) => obj is ResourceConstraint other && Equals(other);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);
    public static bool operator ==(ResourceConstraint? a, ResourceConstraint? b) => Equals(a, b);
    public static bool operator !=(ResourceConstraint? a, ResourceConstraint? b) => !Equals(a, b);

    public ConstraintResult Evaluate(ResourceMetadata facts) => !facts.IsCollection ? _evaluate(facts)
        : CollectionMember != null ? ConstraintResult.Accepted : IsUnresolved ? ConstraintResult.Unknown : ConstraintResult.Rejected;
    public bool MayAccept(ResourceReference? reference) => reference == null || Evaluate(ResourceMetadata.Describe(reference)) != ConstraintResult.Rejected;

    public static ResourceConstraint Extensions(params string[] extensions) {
        if (extensions.Length == 0) throw new ArgumentException("Expected at least one extension.", nameof(extensions));
        var set = extensions.Select(e => "." + e.TrimStart('.').ToLowerInvariant()).ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
        var name = string.Join(",", set.Order(StringComparer.Ordinal));
        return new ResourceConstraint("ext:" + name, name, m => m.Extension == null ? ConstraintResult.Unknown :
            set.Contains(m.Extension) ? ConstraintResult.Accepted : ConstraintResult.Rejected,
            filter: new(name) { Patterns = set.Select(e => "*" + e).ToArray() }) { ExtensionsSet = set };
    }

    /// <summary>File formats plus an optional trait for publishers that have no file name.</summary>
    public static ResourceConstraint Formats(string id, string name, FilePickerFileType filter, MetadataProbe probe,
        Func<string, CancellationToken, Task> validate, string? publishedTrait = null) {
        var extensions = filter.Patterns!.Select(p => p.TrimStart('*')).ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
        return new ResourceConstraint(id, name, m => {
            if (m.Published) return publishedTrait != null && m.Traits?.Contains(publishedTrait) == true
                ? ConstraintResult.Accepted : ConstraintResult.Rejected;
            return m.Extension == null ? ConstraintResult.Unknown :
                extensions.Contains(m.Extension) ? ConstraintResult.Accepted : ConstraintResult.Rejected;
        }, probe, filter, validate) { ExtensionsSet = extensions, UsesPublishedTrait = true, AcceptsPublications = publishedTrait != null };
    }

    public static ResourceConstraint MaxSize(long bytes) {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        return new($"size:{bytes}", $"≤ {bytes} B", m => m.Size == null ? ConstraintResult.Unknown :
            m.Size <= bytes ? ConstraintResult.Accepted : ConstraintResult.Rejected);
    }

    public static ResourceConstraint MaxDimensions(int width, int height) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        return new($"dimensions:{width}x{height}", $"≤ {width}×{height}", m =>
            m.Width > width || m.Height > height ? ConstraintResult.Rejected :
            m.Width == null || m.Height == null ? ConstraintResult.Unknown : ConstraintResult.Accepted);
    }

    public static ResourceConstraint Capability(string name) => new("cap:" + name, name, m => m.Has(name));
    public ResourceConstraint And(ResourceConstraint other) => new(this, '&', other);
    public ResourceConstraint Or(ResourceConstraint other, string? name = null) => new(this, '|', other, name);
    public ResourceConstraint Not() => new(this, '!', null);

    ResourceConstraint(ResourceConstraint left, char op, ResourceConstraint? right, string? name = null)
        : this($"{op}{left.Id.Length}:{left.Id}{right?.Id}", name ?? (op == '!' ? $"非{left.Name}" : $"{left.Name} {op} {right!.Name}"),
            m => Combine(left, op, right, m), filter: Filter(left, op, right)) {
        (_left, _operation, _right) = (left, op, right);
    }

    static FilePickerFileType? Filter(ResourceConstraint left, char op, ResourceConstraint? right) {
        if (op == '!') return null;
        var a = left.Files.Filter;
        var b = right!.Files.Filter;
        if (op == '&') return a == FilePickerFileTypes.All ? b : a;
        if (a.Patterns == null || b.Patterns == null) return null;
        return new($"{left.Name} / {right.Name}") { Patterns = a.Patterns.Union(b.Patterns).ToArray() };
    }

    static ConstraintResult Combine(ResourceConstraint left, char op, ResourceConstraint? right, ResourceMetadata facts) {
        var a = left.Evaluate(facts);
        if (op == '!') return a switch {
            ConstraintResult.Accepted => ConstraintResult.Rejected,
            ConstraintResult.Rejected => ConstraintResult.Accepted,
            _ => ConstraintResult.Unknown
        };
        var decisive = op == '&' ? ConstraintResult.Rejected : ConstraintResult.Accepted;
        if (a == decisive) return a;
        var b = right!.Evaluate(facts);
        return b == decisive || a == b ? b : ConstraintResult.Unknown;
    }

    public ResourceCompatibility AcceptsOutput(ResourceConstraint source) {
        if (this == source) return ResourceCompatibility.Guaranteed;
        if (_alternative != null && source.Member != null) return _alternative.AcceptsOutput(source.Member);
        if (source._alternative != null && Member != null) return ResourceCompatibility.Incompatible;
        if (Member != null || source.Member != null)
            return Member != null && source.Member != null ? Member.AcceptsOutput(source.Member) : ResourceCompatibility.Incompatible;
        if (_operation == '!' && _left == source || source._operation == '!' && source._left == this)
            return ResourceCompatibility.Incompatible;
        if (ExtensionsSet != null && source.ExtensionsSet != null) {
            var publicationsUseExtensions = !UsesPublishedTrait && !source.UsesPublishedTrait;
            if (!ExtensionsSet.Overlaps(source.ExtensionsSet) && (publicationsUseExtensions || !AcceptsPublications || !source.AcceptsPublications))
                return ResourceCompatibility.Incompatible;
            if ((publicationsUseExtensions || !source.AcceptsPublications) && source.ExtensionsSet.IsSubsetOf(ExtensionsSet))
                return ResourceCompatibility.Guaranteed;
        }
        // A union can emit either branch. A restriction must satisfy both branches.
        if (source._operation == '|') {
            var left = AcceptsOutput(source._left!);
            var right = AcceptsOutput(source._right!);
            return left == right ? left : ResourceCompatibility.Conditional;
        }
        if (_operation is '&' or '|') return Merge(_left!.AcceptsOutput(source), _right!.AcceptsOutput(source), _operation == '&');
        if (source._operation == '&') {
            var left = AcceptsOutput(source._left!);
            var right = AcceptsOutput(source._right!);
            if (left == ResourceCompatibility.Incompatible || right == ResourceCompatibility.Incompatible)
                return ResourceCompatibility.Incompatible;
            return Merge(left, right, false);
        }
        return ResourceCompatibility.Conditional;

        static ResourceCompatibility Merge(ResourceCompatibility a, ResourceCompatibility b, bool all) {
            var decisive = all ? ResourceCompatibility.Incompatible : ResourceCompatibility.Guaranteed;
            return a == b || a == decisive ? a : b == decisive ? b : ResourceCompatibility.Conditional;
        }
    }

    public Task<ConstraintResult> CheckAsync(ResourceReference reference, IServiceProvider? services, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        var facts = ResourceMetadata.Describe(reference);
        var result = Evaluate(facts);
        if (result != ConstraintResult.Unknown) return Task.FromResult(result);
        var path = (reference as FileReference)?.Resolve(services);
        var open = reference.ResolveReader(services);
        if (open == null) return Task.FromResult(ConstraintResult.Unknown);
        return Task.Run(async () => {
            if (path != null) facts = facts with { Size = new FileInfo(path).Length };
            if (Evaluate(facts) == ConstraintResult.Unknown)
                facts = await ProbeAsync(new(path, open), facts, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return Evaluate(facts);
        }, token);
    }

    async ValueTask<ResourceMetadata> ProbeAsync(ResourceProbe source, ResourceMetadata facts, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (_left == null) return _probe == null ? facts : await _probe(source, facts, token).ConfigureAwait(false);
        if (_left.Evaluate(facts) != ConstraintResult.Rejected || _operation == '!')
            facts = await _left.ProbeAsync(source, facts, token).ConfigureAwait(false);
        if (_right != null && _right.Evaluate(facts) != ConstraintResult.Rejected)
            facts = await _right.ProbeAsync(source, facts, token).ConfigureAwait(false);
        return facts;
    }

    async Task ValidateFileAsync(string path, CancellationToken token) {
        if (await CheckAsync(new FileReference.External(path), null, token).ConfigureAwait(false) != ConstraintResult.Accepted)
            throw new InvalidDataException($"资源不满足约束：{Name}。");
        await ValidateContentAsync(path, token).ConfigureAwait(false);
    }

    async Task ValidateContentAsync(string path, CancellationToken token) {
        if (_validate != null) await _validate(path, token).ConfigureAwait(false);
        if (_left == null || _operation == '!') return;
        if (_operation == '|') {
            var branch = await _left.CheckAsync(new FileReference.External(path), null, token).ConfigureAwait(false) == ConstraintResult.Accepted ? _left : _right!;
            await branch.ValidateContentAsync(path, token).ConfigureAwait(false);
        } else {
            await _left.ValidateContentAsync(path, token).ConfigureAwait(false);
            await _right!.ValidateContentAsync(path, token).ConfigureAwait(false);
        }
    }
}
