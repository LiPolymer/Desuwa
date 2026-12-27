using System.Buffers.Binary;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Desuwa.Framework.Assets;
using Desuwa.Media;
using SkiaSharp;

namespace Desuwa.CorePlugin.Sources.Media;

public static class MediaFiles {
    static readonly string[] ImagePatterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp"];
    static readonly string[] VideoPatterns = [
        "*.mp4", "*.webm", "*.mkv", "*.mov", "*.wmv", "*.m4v", "*.avi", "*.mpg", "*.mpeg",
        "*.ts", "*.m2ts", "*.mts", "*.flv", "*.ogv", "*.3gp", "*.mxf", "*.ivf"
    ];

    public static FilePickerFileType Images { get; } = new("图片 / 动图") { Patterns = ImagePatterns };
    public static FilePickerFileType Videos { get; } = new("视频文件") { Patterns = VideoPatterns };

    public static ResourceConstraint Image { get; } = ResourceConstraint.Formats("image", "图片", Images, ImageFacts, ValidateImageAsync, "image");
    public static ResourceConstraint Video { get; } = ResourceConstraint.Formats("video", "视频", Videos, VideoFacts, ValidateVideoAsync);
    public static ResourceConstraint Visual { get; } = Image.Or(Video, "视觉媒体");
    internal static bool UsesVideo(ResourceReference? source) => source != null && Video.MayAccept(source);

    public static FileSlotType ImageSlot => Image.Files;
    public static FileSlotType VideoSlot => Video.Files;
    public static FileSlotType AlbumSlot { get; } = new("图片文件夹", ImageSlot);

    static ValueTask<ResourceMetadata> ImageFacts(ResourceProbe source, ResourceMetadata facts, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        using var stream = source.OpenRead();
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("无法读取图片信息。");
        var capabilities = facts.Capabilities ?? System.Collections.Immutable.ImmutableHashSet<string>.Empty;
        if (codec.FrameCount > 1) capabilities = capabilities.Add("timeline");
        if (codec.Info.AlphaType != SKAlphaType.Opaque) capabilities = capabilities.Add("alpha");
        return ValueTask.FromResult(facts with { Width = codec.Info.Width, Height = codec.Info.Height, Capabilities = capabilities });
    }

    static ValueTask<ResourceMetadata> VideoFacts(ResourceProbe source, ResourceMetadata facts, CancellationToken token) {
        var info = VideoProbe.Describe(source.Path!, token);
        var capabilities = (facts.Capabilities ?? System.Collections.Immutable.ImmutableHashSet<string>.Empty).Add("timeline");
        if (info.HasAudio) capabilities = capabilities.Add("audio");
        return ValueTask.FromResult(facts with { Width = info.Width, Height = info.Height, Capabilities = capabilities,
            Duration = info.Duration > 0 ? TimeSpan.FromSeconds(info.Duration) : null });
    }

    internal static bool MayAnimate(ResourceReference? source) {
        if (source is PublishedResourceReference snapshot) return snapshot.Metadata.Has("timeline") != ConstraintResult.Rejected;
        var extension = (source as FileReference)?.FileExtension;
        return string.Equals(extension, ".gif", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(extension, ".webp", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsImage(string path) => Matches(path, ImagePatterns);
    public static bool IsVideo(string path) => Matches(path, VideoPatterns);

    static bool Matches(string path, string[] patterns) {
        var extension = Path.GetExtension(path.AsSpan());
        foreach (var pattern in patterns) {
            if (extension.Equals(pattern.AsSpan(1), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static string[] ScanImages(string? folder) =>
        string.IsNullOrWhiteSpace(folder) ? [] : AlbumSlot.Scan(folder);

    public static Task ValidateImageAsync(string path, CancellationToken cancellationToken) =>
        Task.Run(() => DecodeImage(path, cancellationToken, preview: false), cancellationToken);

    internal static Bitmap? DecodeImage(string path, CancellationToken cancellationToken, bool preview) {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsImage(path))
            throw new InvalidDataException("不支持此图片格式。");
        try {
            using var stream = File.OpenRead(path);
            if (!HasCompleteImage(stream))
                throw new InvalidDataException("图片文件不完整或格式不受支持。");
            stream.Position = 0;
            using var codec = SKCodec.Create(stream);
            if (codec == null || codec.Info is not { Width: > 0, Height: > 0 } source)
                throw new InvalidDataException("无法解码图片，请确认文件完整。");
            var info = new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            if ((long)info.Width * info.Height > Array.MaxLength / 4)
                throw new InvalidDataException("图片尺寸过大，无法载入。");

            if (preview)
                return PreviewFrame.DecodeFirst(codec, info, cancellationToken);

            var count = Math.Max(1, codec.FrameCount);
            var frames = count > 1 ? codec.FrameInfo : null;
            cancellationToken.ThrowIfCancellationRequested();
            using var bitmap = new SKBitmap();
            if (!bitmap.TryAllocPixels(info))
                throw new InvalidDataException("内存不足，无法载入此图片。");
            var pixels = bitmap.GetPixels();
            for (int index = 0; index < count; index++) {
                cancellationToken.ThrowIfCancellationRequested();
                var options = index > 0 && frames != null && frames[index].RequiredFrame == index - 1
                    ? new SKCodecOptions(index, index - 1)
                    : new SKCodecOptions(index);
                if (codec.GetPixels(info, pixels, bitmap.RowBytes, options) != SKCodecResult.Success)
                    throw new InvalidDataException("图片数据不完整或已损坏。");
            }
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException) {
            throw new IOException("无法读取图片，请确认文件可访问且格式受支持。", ex);
        }
    }

    // Some decoders can return all pixels even when the final block is missing.
    static bool HasCompleteImage(FileStream stream) {
        Span<byte> header = stackalloc byte[12];
        if (stream.Length < header.Length)
            return false;
        stream.ReadExactly(header);
        if (header.StartsWith("BM"u8))
            return BinaryPrimitives.ReadUInt32LittleEndian(header[2..]) <= stream.Length;
        if (header.StartsWith("RIFF"u8) && header[8..].SequenceEqual("WEBP"u8))
            return BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) <= stream.Length - 8;

        Span<byte> tail = stackalloc byte[12];
        stream.Seek(-tail.Length, SeekOrigin.End);
        stream.ReadExactly(tail);
        if (header.StartsWith("GIF"u8))
            return tail[^2] == 0 && tail[^1] == 0x3b;
        if (header[0] == 0xff && header[1] == 0xd8)
            return tail[^2] == 0xff && tail[^1] == 0xd9;
        ReadOnlySpan<byte> pngEnd = [0, 0, 0, 0, 0x49, 0x45, 0x4e, 0x44, 0xae, 0x42, 0x60, 0x82];
        return header[0] == 0x89 && header[1..].StartsWith("PNG"u8) && tail.SequenceEqual(pngEnd);
    }

    public static async Task ValidateVideoAsync(string path, CancellationToken cancellationToken) {
        using var frame = await ProbeVideoAsync(path, cancellationToken);
    }

    internal static Task<Bitmap> ProbeVideoAsync(string path, CancellationToken cancellationToken, bool disableAlpha = false) {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsVideo(path))
            throw new InvalidDataException("不支持此视频格式。");
        return VideoProbe.FirstFrameAsync(path, cancellationToken, disableAlpha);
    }
}
