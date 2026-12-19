using System;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Assets;
using Desuwa.Services;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Views;

internal sealed class AssetTile(AssetEntry entry, string kind, bool missing, AssetThumbnails thumbnails,
    string size, bool playable) : ObservableObject {
    bool _selected;
    internal AssetEntry Entry => entry;
    internal AssetId Id => entry.Reference.AssetId;
    public string Kind => kind;
    public string FileSize => size;
    public string GroupName => entry.Group.Length == 0 ? "未分组" : entry.Group;
    public bool Album => entry.IsDirectory;
    public bool Playable => playable;
    internal bool Missing => missing;
    internal AssetThumbnails Thumbnails => thumbnails;
    public bool Selected { get => _selected; internal set => SetProperty(ref _selected, value); }
    public string Name => entry.Name;
    public bool Favorite => entry.IsFavorite;
    public string Caption => missing ? $"素材缺失 · {kind}" : $"{kind} · {size}";
    public string Description => $"{Name}\n{Caption} · {GroupName}" + (entry.Tags.Length == 0 ? "" : $"\n#{string.Join("  #", entry.Tags)}");
}

internal sealed class AssetCover : Grid {
    static readonly DrawingBrush Checker = new() {
        Drawing = new GeometryDrawing { Brush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
            Geometry = Geometry.Parse("M0 0H6V6H0Z M6 6H12V12H6Z") },
        DestinationRect = new RelativeRect(0, 0, 12, 12, RelativeUnit.Absolute), TileMode = TileMode.Tile
    };

    readonly FluentIcon _fallback = new() { FontSize = 20, Opacity = 0.6 };
    readonly Image _image = new() { Stretch = Stretch.Uniform };
    CancellationTokenSource? _loading;
    AssetTile? _tile;
    bool _visible;

    public AssetCover() {
        Background = Checker;
        Children.Add(_fallback);
        Children.Add(_image);
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => {
            _visible = false;
            Bind(null);
        };
        DataContextChanged += (_, _) => Refresh();
        EffectiveViewportChanged += ViewportChanged;
    }

    void ViewportChanged(object? sender, EffectiveViewportChangedEventArgs e) {
        _visible = e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
        Refresh();
    }

    void Refresh() => Bind(_visible && IsLoaded ? DataContext as AssetTile : null);

    async void Bind(AssetTile? tile) {
        if (_tile == tile)
            return;
        _loading?.Cancel();
        _loading = null;
        if (_image.Source is Bitmap bitmap && _tile is { } old) {
            _image.Source = null;
            old.Thumbnails.Return(old.Id, bitmap);
        }
        _tile = tile;
        _fallback.IsVisible = true;
        _fallback.Icon = tile?.Missing == true ? Icon.Warning : tile?.Entry.IsDirectory == true ? Icon.Folder : Icon.ImageMultiple;
        if (tile == null || tile.Missing)
            return;
        using var request = _loading = new CancellationTokenSource();
        try {
            if (await tile.Thumbnails.RentAsync(tile.Entry, request.Token) is not { } preview)
                return;
            if (request.IsCancellationRequested) {
                preview.Dispose();
                return;
            }
            _fallback.IsVisible = false;
            _image.Source = preview;
        } catch (OperationCanceledException) when (request.IsCancellationRequested) {
        } finally {
            if (_loading == request)
                _loading = null;
        }
    }
}
