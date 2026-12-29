using System;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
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
    ScenePresetItemViewModel? _item;
    CancellationTokenSource? _loading;
    bool _inView;

    public GalleryCover() {
        ClipToBounds = true;
        Children.Add(_fallback);
        Children.Add(_image);
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);
        Loaded += (_, _) => Bind(DataContext as ScenePresetItemViewModel);
        Unloaded += (_, _) => Bind(null);
        DataContextChanged += (_, _) => {
            if (IsLoaded) Bind(DataContext as ScenePresetItemViewModel);
        };
        EffectiveViewportChanged += (_, e) => {
            bool visible = e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
            if (visible == _inView) return;
            _inView = visible;
            CheckMedia(null);
            Reload(null);
        };
    }

    void Bind(ScenePresetItemViewModel? item) {
        if (_item == item) return;
        if (_item != null) {
            _item.Gallery.Covers.Invalidated -= Reload;
            _item.Gallery.MediaRefreshRequested -= CheckMedia;
        }
        _item = item;
        if (item != null) {
            item.Gallery.Covers.Invalidated += Reload;
            item.Gallery.MediaRefreshRequested += CheckMedia;
            CheckMedia(null);
        }
        SetCover(null);
        Reload(null);
    }

    void CheckMedia(string? id) {
        if (_inView && _item is { } item && (id == null || item.Id == id))
            _ = item.Gallery.CheckMediaAsync(item);
    }

    void SetCover(Bitmap? bitmap) {
        var old = _image.Source as Bitmap;
        _image.Source = bitmap;
        _fallback.IsVisible = bitmap == null;
        old?.Dispose();
    }

    async void Reload(string? id) {
        if (id != null && _item?.Id != id) return;
        _loading?.Cancel();
        if (!_inView || _item is not { } item) {
            SetCover(null);
            return;
        }
        using var request = _loading = new CancellationTokenSource();
        try {
            var cover = await item.Gallery.Covers.LoadAsync(item.Id, request.Token);
            if (request.IsCancellationRequested) cover?.Dispose();
            else SetCover(cover);
        } catch (OperationCanceledException) when (request.IsCancellationRequested) {
        } catch (Exception ex) when (SceneCoverService.ImageError(ex)) {
            if (!request.IsCancellationRequested) SetCover(null);
        } finally {
            if (_loading == request) _loading = null;
        }
    }
}
