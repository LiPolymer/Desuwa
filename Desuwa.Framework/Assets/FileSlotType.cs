using Avalonia.Platform.Storage;

namespace Desuwa.Framework.Assets;

// A directory slot references a live directory or an ordered snapshot of its matching files.
public sealed class FileSlotType {
    readonly Func<string, bool> _accepts;
    readonly Func<string, CancellationToken, Task> _validate;

    public string Name { get; }
    public ResourceType? ResourceType { get; init; }

    public bool AcceptsResource(ResourceReference? reference) => reference switch {
        null => true,
        FileReference.External file => Accepts(file.Path),
        FileReference.Managed file => Accepts("asset" + file.Extension),
        PublishedResourceReference published => published.Type == ResourceType,
        _ => false
    };
    public FilePickerFileType Filter { get; }
    public FileSlotType? MemberType { get; }
    public bool IsDirectory => MemberType != null;

    public FileSlotType(string name, FilePickerFileType filter, Func<string, bool> accepts,
        Func<string, CancellationToken, Task> validate) {
        Name = name;
        Filter = filter;
        _accepts = accepts;
        _validate = validate;
    }

    public FileSlotType(string name, FileSlotType memberType) {
        if (memberType.IsDirectory)
            throw new ArgumentException("Nested directory slots are not supported.", nameof(memberType));
        Name = name;
        Filter = memberType.Filter;
        MemberType = memberType;
        _accepts = Directory.Exists;
        _validate = ValidateDirectoryAsync;
    }

    public bool Accepts(string path) => _accepts(path);

    public bool Exists(string path) {
        if (MemberType == null)
            return File.Exists(path);
        try {
            return Directory.EnumerateFiles(path).Any(MemberType._accepts);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) {
            return false;
        }
    }

    public string[] Scan(string path) {
        if (MemberType == null)
            throw new InvalidOperationException("Not a directory slot.");
        try {
            return Directory.EnumerateFiles(path).Where(MemberType._accepts).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) {
            return [];
        }
    }

    public Task ValidateAsync(string path, CancellationToken token) => _validate(path, token);

    async Task ValidateDirectoryAsync(string path, CancellationToken token) {
        // A live directory is usable as long as one entry can be read.
        foreach (var file in await Task.Run(() => Scan(path), token)) {
            token.ThrowIfCancellationRequested();
            try {
                await MemberType!.ValidateAsync(file, token);
                return;
            } catch (Exception ex) when (ex is IOException or InvalidDataException) { }
        }
        throw new IOException($"文件夹中没有可用的{MemberType!.Name}。");
    }
}
