using System;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Prefabs;
using Desuwa.Services;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Views;

internal sealed class AssetTile(AssetEntry entry, string kind, bool missing, AssetThumbnails thumbnails,
    string size, bool playable) : ObservableObject {
    bool _selected;
    internal AssetEntry Entry => entry;
    internal AssetId Id => entry.Reference.AssetId;
    internal Guid? PrefabId { get; init; }
    internal PrefabSource PrefabSource { get; init; }
    internal PrefabLibrary? PrefabOwner { get; init; }
    internal AssetLibrary? BundleAssetLibrary { get; init; }
    internal bool IsSceneBundle { get; init; }
    internal bool IsPrefab => PrefabId.HasValue;
    internal bool IsModifierPrefab => entry.KindId == PrefabPlugin.ModifierTypeId;
    public string Kind => kind;
    public string FileSize => size;
    public string GroupName => IsPrefab
        ? entry.Group
        : IsSceneBundle ? "当前壁纸"
        : (entry.Group.Length == 0 ? "未分组" : entry.Group);
    public bool Album => entry.IsDirectory;
    public bool Playable => playable;
    internal bool Missing => missing;
    internal AssetThumbnails Thumbnails => thumbnails;
    public bool Selected { get => _selected; internal set => SetProperty(ref _selected, value); }
    public string Name => entry.Name;
    public bool Favorite => entry.IsFavorite;
    public string Caption => IsPrefab ? $"{kind} · {GroupName}" : missing ? $"素材缺失 · {kind}" : IsSceneBundle ? $"{kind} · 当前壁纸" : $"{kind} · {size}";
    public string Description => $"{Name}\n{Caption}" + (IsModifierPrefab
        ? "\n拖到修饰器栈添加实例，" + (PrefabSource == PrefabSource.Plugin ? "右键另存可编辑副本" : "双击编辑预置") : PrefabSource == PrefabSource.Plugin
        ? "\n拖到桌面创建实例，右键另存可编辑副本" : IsPrefab ? "\n拖到桌面创建实例，双击或右键编辑" :
        $" · {GroupName}" + (entry.Tags.Length == 0 ? "" : $"\n#{string.Join("  #", entry.Tags)}"));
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
        if (tile?.IsPrefab == true) {
            _fallback.Icon = tile.IsModifierPrefab ? Icon.Layer : Icon.Cube;
            _fallback.FontSize = 26;
            _fallback.Opacity = 0.88;
            return;
        }
        _fallback.FontSize = 20;
        _fallback.Opacity = 0.6;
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
