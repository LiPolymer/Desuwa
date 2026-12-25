using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.Services;
using Desuwa.ViewModels;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Views;

public sealed class GalleryCover : Grid {
    readonly FluentIcon _fallback = new() { Icon = Icon.ImageMultiple, FontSize = 22, Opacity = 0.65 };
    readonly Image _image = new() { Stretch = Stretch.UniformToFill };
    readonly Decorator _stage = new() { Opacity = 0, IsHitTestVisible = false };
    readonly Decorator _motion = new() { IsHitTestVisible = false };
    ScenePresetItemViewModel? _item;
    CancellationTokenSource? _loading;
    CancellationTokenSource? _hover;
    GalleryPreview? _live;
    GalleryMetadata? _metadata;
    CoverKey? _mediaKey;
    bool _inView;
    bool _hasMotion;

    public GalleryCover() {
        Background = Brushes.Transparent;
        ClipToBounds = true;
        Children.Add(_fallback);
        Children.Add(_image);
        Children.Add(_stage);
        Children.Add(_motion);
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);
        Loaded += (_, _) => Bind(DataContext as ScenePresetItemViewModel);
        Unloaded += (_, _) => {
            _inView = false;
            Bind(null);
        };
        DataContextChanged += (_, _) => {
            if (IsLoaded)
                Bind(DataContext as ScenePresetItemViewModel);
        };
        EffectiveViewportChanged += ViewportChanged;
        PointerEntered += (_, _) => StartHover();
        PointerMoved += (_, e) => {
            if (_live?.Surface is { NeedsPointerPreview: true } surface)
                surface.PreviewPointer(e.GetPosition(surface));
        };
        PointerExited += (_, _) => StopHover();
    }

    void Bind(ScenePresetItemViewModel? item) {
        if (_item == item)
            return;
        if (_item != null)
            _item.Previews.Invalidated -= Reload;
        Clear();
        _item = item;
        if (item != null) {
            item.Previews.Invalidated += Reload;
            Reload(null);
        }
    }

    void ViewportChanged(object? sender, EffectiveViewportChangedEventArgs e) {
        var visible = e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
        if (visible == _inView)
            return;
        _inView = visible;
        Reload(null);
    }

    void Clear() {
        StopHover();
        _loading?.Cancel();
        _loading = null;
        _metadata = null;
        _mediaKey = null;
        SetCover(null);
    }

    void SetCover(Bitmap? bitmap) {
        var old = _image.Source as Bitmap;
        _image.Source = bitmap;
        _fallback.IsVisible = bitmap == null;
        old?.Dispose();
    }

    async void Reload(string? id) {
        if (_item is not { } item || id != null && item.Id != id)
            return;
        if (!_inView || !item.Previews.Visible) {
            Clear();
            return;
        }
        StopHover();
        _loading?.Cancel();
        using var request = _loading = new CancellationTokenSource();
        try {
            if (!await item.Gallery.CheckMediaAsync(item) || request.IsCancellationRequested)
                return;
            var metadata = item.Metadata;
            var key = metadata == null ? null : await metadata.FingerprintAsync(item.Id, request.Token);
            if (request.IsCancellationRequested)
                return;
            var force = id != null;
            if (!force && _image.Source != null && metadata != null && _metadata == metadata && _mediaKey == key) {
                if (IsPointerOver)
                    StartHover();
                return;
            }
            var (cover, hasMotion) = await item.Previews.CoverAsync(item.Id, _stage, request.Token);
            if (request.IsCancellationRequested)
                cover.Dispose();
            else {
                _metadata = metadata;
                _mediaKey = key;
                _hasMotion = hasMotion;
                SetCover(cover);
                if (IsPointerOver)
                    StartHover();
            }
        } catch (OperationCanceledException) when (request.IsCancellationRequested) {
        } catch (Exception ex) when (PreviewError(ex)) {
            if (!request.IsCancellationRequested)
                SetCover(null);
        } finally {
            if (_loading == request)
                _loading = null;
        }
    }

    async void StartHover() {
        if (!_hasMotion || _hover != null || _item is not { } item || !_inView || !item.Previews.Visible || _image.Source == null)
            return;
        item.Previews.ClaimPreview(StopHover);
        var hover = _hover = new CancellationTokenSource();
        try {
            await Task.Delay(400, hover.Token);
            var preview = await item.Previews.AnimateAsync(item.Id, hover.Token);
            if (hover.IsCancellationRequested) {
                preview.Dispose();
                return;
            }
            _live = preview;
            _motion.Child = preview.View;
            _image.IsVisible = false;
        } catch (OperationCanceledException) when (hover.IsCancellationRequested) {
        } catch (Exception ex) when (PreviewError(ex)) {
            if (_hover == hover)
                StopHover();
        }
    }

    void StopHover() {
        if (_hover == null)
            return;
        _item?.Previews.ReleasePreview(StopHover);
        _hover.Cancel();
        _hover.Dispose();
        _hover = null;
        _motion.Child = null;
        _live?.Dispose();
        _live = null;
        _image.IsVisible = true;
    }

    static bool PreviewError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or NotSupportedException or InvalidOperationException or ArgumentException or COMException;
}
