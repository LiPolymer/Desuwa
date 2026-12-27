using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

/// <summary>
/// Coordinates Gallery hover live previews while delegating cover caching/rendering to <see cref="SceneCoverService"/>.
/// </summary>
internal sealed class GalleryPreviews(SceneCoverService covers) {
    Action? _stopPreview;

    internal SceneCoverService Covers => covers;
    internal bool Visible { get; private set; }
    internal event Action<string?>? Invalidated {
        add => covers.Invalidated += value;
        remove => covers.Invalidated -= value;
    }

    internal void SetVisible(bool visible) {
        if (Visible == visible)
            return;
        Visible = visible;
        covers.Invalidate();
    }

    internal void MarkCoverStale(string id) => covers.MarkCoverStale(id);
    internal void Invalidate(string? id = null) => covers.Invalidate(id);

    internal void StopPreview() => _stopPreview?.Invoke();

    internal void ClaimPreview(Action stop) {
        StopPreview();
        _stopPreview = stop;
    }

    internal void ReleasePreview(Action stop) {
        if (_stopPreview == stop)
            _stopPreview = null;
    }

    internal Task<byte[]?> ReadCoverPngAsync(string id, CancellationToken token) =>
        covers.ReadCoverPngAsync(id, token);

    internal Task RemoveAsync(string id) => covers.RemoveAsync(id);

    internal Task<(Bitmap Image, bool HasMotion)> CoverAsync(string id, Decorator mount, CancellationToken token) =>
        covers.CoverAsync(id, mount, token);

    internal Task<GalleryPreview> AnimateAsync(string id, CancellationToken token) =>
        covers.AnimateAsync(id, token);
}

internal sealed class GalleryPreview : IDisposable {
    readonly SceneSession _session;
    readonly IDisposable? _ownedServices;
    internal Viewbox View { get; }
    internal SceneSurface Surface { get; }

    GalleryPreview(SceneSession session, IDisposable? ownedServices = null) {
        _session = session;
        _ownedServices = ownedServices;
        var surface = Surface = session.CreateSurface();
        // Preserve desktop coordinates (pins, typography, nested clipping) before scaling the whole scene.
        surface.Width = 1920;
        surface.Height = 1080;
        surface.TargetFps = 24;
        View = new Viewbox { Child = surface, Stretch = Stretch.Uniform, IsHitTestVisible = false };
    }

    internal static async Task<GalleryPreview> CreateAsync(SceneDocument document, PluginRegistry registry,
        IServiceProvider services, ScenePurpose purpose, CancellationToken token,
        IReadOnlyDictionary<Guid, ParameterValue>? overrides = null, IDisposable? ownedServices = null) {
        token.ThrowIfCancellationRequested();
        var session = new SceneSession(document, registry, purpose, services);
        if (overrides is { Count: > 0 })
            session.VariableOverrides.ReplaceAll(overrides);
        try {
            var preview = new GalleryPreview(session, ownedServices);
            await PrepareAsync(session, preview.Surface, token);
            token.ThrowIfCancellationRequested();
            return preview;
        } catch {
            session.Dispose();
            ownedServices?.Dispose();
            throw;
        }
    }

    // Each mounted prefab owns a scene scope, including its own still-frame loaders.
    static async Task PrepareAsync(SceneSession session, SceneSurface surface, CancellationToken token) {
        await session.Registry.PreparePreviewAsync(session, token);
        foreach (var host in surface.Hosts) {
            token.ThrowIfCancellationRequested();
            if (host.Context.Element is PrefabElement instance &&
                surface.TryGetPrefabTarget(instance.Id, out var nested, out var child, out _))
                await PrepareAsync(nested!, child!, token);
        }
    }

    internal RenderTargetBitmap Capture(Decorator mount) {
        var pixels = new PixelSize(384, 216);
        var bitmap = new RenderTargetBitmap(pixels);
        try {
            // Attach briefly for theme inheritance and ScrollViewer templates. The parent is transparent.
            mount.Child = View;
            var size = new Size(pixels.Width, pixels.Height);
            View.Measure(size);
            View.Arrange(new Rect(size));
            bitmap.Render(View);
            return bitmap;
        } catch {
            bitmap.Dispose();
            throw;
        } finally {
            mount.Child = null;
        }
    }

    public void Dispose() {
        View.Child = null;
        _session.Dispose();
        _ownedServices?.Dispose();
    }
}
