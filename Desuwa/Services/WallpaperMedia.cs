using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Image;
using Desuwa.CorePlugin.Elements.Slideshow;
using Desuwa.CorePlugin.Elements.Video;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

internal enum MediaKind { Image, Video, Folder, Scene }

internal sealed record WallpaperSource(MediaKind Kind, string Name, string[] Paths) {
    internal static WallpaperSource Identify(string[] paths) {
        if (paths.Length == 0 || paths.Any(string.IsNullOrWhiteSpace))
            throw new IOException("请选择本地文件或图片文件夹。");
        var path = Path.TrimEndingDirectorySeparator(paths[0]);
        if (paths.Length > 1) {
            if (!paths.All(MediaFiles.IsImage))
                throw new IOException("批量添加仅支持将多张图片制作为幻灯片。视频、文件夹和场景请逐个添加。");
            return new WallpaperSource(MediaKind.Folder, "图片轮播", paths);
        }
        if (Directory.Exists(path)) {
            var folder = Path.GetFileName(path);
            return new WallpaperSource(MediaKind.Folder, folder.Length == 0 ? "图片轮播" : folder, paths);
        }
        var kind = Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase) ? MediaKind.Scene
            : MediaFiles.IsImage(path) ? MediaKind.Image
            : MediaFiles.IsVideo(path) ? MediaKind.Video
            : throw new IOException("不支持此格式。请选择图片、GIF、视频、图片文件夹或场景 JSON。");
        var name = Path.GetFileNameWithoutExtension(path);
        return new WallpaperSource(kind, string.IsNullOrWhiteSpace(name) ? "新建壁纸" : name, paths);
    }
}

internal sealed record MediaReference(MediaKind Kind, string Path) {
    internal bool Missing {
        get {
            if (Kind != MediaKind.Folder)
                return !File.Exists(Path);
            try {
                return !Directory.EnumerateFiles(Path).Any(MediaFiles.IsImage);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) {
                return true;
            }
        }
    }

    internal static IEnumerable<MediaReference> Enumerate(Element element) {
        switch (element) {
            case ImageElement image when !string.IsNullOrWhiteSpace(image.Path):
                yield return new(MediaKind.Image, image.Path);
                break;
            case VideoElement video when !string.IsNullOrWhiteSpace(video.Path):
                yield return new(MediaKind.Video, video.Path);
                break;
            case SlideshowElement slides when !string.IsNullOrWhiteSpace(slides.FolderPath):
                yield return new(MediaKind.Folder, slides.FolderPath);
                break;
            case IContainer container:
                foreach (var child in container.Children)
                    foreach (var reference in Enumerate(child))
                        yield return reference;
                break;
        }
    }

    internal bool Replace(Element element, string replacement) {
        switch (element) {
            case ImageElement image when Kind == MediaKind.Image && image.Path == Path:
                image.Path = replacement;
                return true;
            case VideoElement video when Kind == MediaKind.Video && video.Path == Path:
                video.Path = replacement;
                return true;
            case SlideshowElement slides when Kind == MediaKind.Folder && slides.FolderPath == Path:
                slides.FolderPath = replacement;
                return true;
            case IContainer container:
                bool changed = false;
                foreach (var child in container.Children)
                    changed |= Replace(child, replacement);
                return changed;
            default:
                return false;
        }
    }
}

internal sealed class WallpaperMedia(AssetStore assets) {
    internal async Task<SceneDocument> CreateAsync(WallpaperSource source, bool managed, CancellationToken token) {
        var path = await PrepareAsync(source, managed, token);
        Element media = source.Kind switch {
            MediaKind.Image => new ImageElement { Path = path, Stretch = Stretch.UniformToFill },
            MediaKind.Video => new VideoElement { Path = path, IsMuted = true, IsLooping = true, Stretch = Stretch.UniformToFill },
            MediaKind.Folder => new SlideshowElement { FolderPath = path, Stretch = Stretch.UniformToFill },
            _ => throw new ArgumentException("场景文件应直接导入。", nameof(source))
        };
        media.Name = source.Name;
        var document = SceneTemplates.Blank();
        var root = (IContainer)document.Root;
        root.Children.Add(media);
        ((FreeArrangement)root.Arrangement).GetPlacement(media).SetFill();
        return document;
    }

    internal async Task<string> PrepareAsync(WallpaperSource source, bool managed, CancellationToken token) {
        var path = Path.GetFullPath(source.Paths[0]);
        switch (source.Kind) {
            case MediaKind.Image:
                await MediaFiles.ValidateImageAsync(path, token);
                break;
            case MediaKind.Video:
                await MediaFiles.ValidateVideoAsync(path, token);
                break;
            case MediaKind.Folder:
                if (source.Paths.Length > 1 && !managed)
                    throw new IOException("多张散图需要复制到素材库。要引用原件，请选择图片文件夹。");
                var images = source.Paths.Length > 1 ? source.Paths
                    : await Task.Run(() => MediaFiles.ScanImages(path), token);
                if (images.Length == 0)
                    throw new IOException("该文件夹中没有可用的图片。请选择包含图片的文件夹。");
                foreach (var image in images) {
                    token.ThrowIfCancellationRequested();
                    try {
                        await MediaFiles.ValidateImageAsync(image, token);
                    } catch (Exception ex) when (ex is IOException or InvalidDataException) {
                        // A live slideshow skips unreadable entries. Never silently omit a file from a managed copy.
                        if (!managed)
                            continue;
                        throw new IOException($"无法添加 {Path.GetFileName(image)}：{ex.Message}", ex);
                    }
                    if (!managed)
                        return path;
                }
                if (!managed)
                    throw new IOException("该文件夹中的图片均无法解码。");
                return await assets.StoreAlbumAsync(images, token);
            default:
                throw new ArgumentException("请选择媒体素材。", nameof(source));
        }
        return managed ? await assets.StoreFileAsync(path, token) : path;
    }
}
