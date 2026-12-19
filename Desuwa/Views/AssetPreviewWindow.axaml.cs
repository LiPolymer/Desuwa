using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Desuwa.Framework.Assets;
using Desuwa.Services;
using FluentIcons.Common;

namespace Desuwa.Views;

public partial class AssetPreviewWindow : Window {
    AssetLibrary? _library;
    IReadOnlyList<AssetEntry> _items = [];
    int _index;
    IAssetPreview? _preview;
    Func<AssetEntry, bool>? _canCreate;
    Func<AssetEntry, Task>? _create;
    IDisposable? _themeBinding;
    bool _updatingFavorite;
    bool _positioned;

    public AssetPreviewWindow() {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Closed += OnWindowClosed;
    }

    internal void ShowFor(Window owner, AssetLibrary library, AssetEntry current,
        IReadOnlyList<AssetEntry>? items = null,
        Func<AssetEntry, bool>? canCreate = null,
        Func<AssetEntry, Task>? create = null) {
        if (_library != library) {
            if (_library != null)
                _library.Changed -= OnLibraryChanged;
            _library = library;
            _library.Changed += OnLibraryChanged;
        }
        _canCreate = canCreate;
        _create = create;
        var list = items is { Count: > 0 } ? items.ToList() : [current];
        var index = list.FindIndex(entry => entry.Reference.AssetId == current.Reference.AssetId);
        if (index < 0) {
            list.Insert(0, current);
            index = 0;
        }
        _items = list;
        _index = index;

        _themeBinding?.Dispose();
        _themeBinding = Bind(RequestedThemeVariantProperty, owner.GetObservable(ActualThemeVariantProperty));
        Topmost = owner.Topmost;

        if (!_positioned) {
            PositionOn(owner);
            _positioned = true;
        }
        DisplayCurrent();
        if (!IsVisible)
            Show(owner);
        else
            Activate();
    }

    void PositionOn(Window owner) {
        if (owner.Screens.ScreenFromWindow(owner) is { } screen) {
            var area = screen.WorkingArea;
            var scale = screen.Scaling;
            var maxW = Math.Max(MinWidth, area.Width / scale - 48);
            var maxH = Math.Max(MinHeight, area.Height / scale - 48);
            Width = Math.Clamp(Width, MinWidth, maxW);
            Height = Math.Clamp(Height, MinHeight, maxH);
            int width = (int)Math.Round(Width * scale);
            int height = (int)Math.Round(Height * scale);
            Position = new PixelPoint(
                area.X + Math.Max(0, (area.Width - width) / 2),
                area.Y + Math.Max(0, (area.Height - height) / 2));
        } else {
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
    }

    AssetEntry? Current => _index >= 0 && _index < _items.Count ? _items[_index] : null;

    void OnLibraryChanged() {
        if (!Dispatcher.UIThread.CheckAccess()) {
            Dispatcher.UIThread.Post(OnLibraryChanged);
            return;
        }
        if (_library == null || Current is not { } current)
            return;
        if (_library.Find(current.Reference.AssetId) is { } updated) {
            var copy = _items.ToArray();
            copy[_index] = updated;
            _items = copy;
            UpdateHeader(updated);
        }
    }

    void DisplayCurrent() {
        DisposePreview();
        if (_library == null || Current is not { } entry)
            return;

        NavPanel.IsVisible = _items.Count > 1;
        PositionText.Text = $"{_index + 1} / {_items.Count}";
        UpdateHeader(entry);

        var path = _library.Resolve(entry.Reference);
        var kind = _library.Kind(entry);
        var exists = path != null && (kind?.Type.Exists(path) ?? (entry.IsDirectory ? Directory.Exists(path) : File.Exists(path)));
        RevealButton.IsEnabled = exists;

        if (!exists || path == null) {
            _preview = new StaticMessagePreview("素材文件缺失，无法预览。");
        } else if (kind?.CreatePreview is { } factory) {
            _preview = factory(path);
        } else {
            _preview = new ThumbnailFallbackPreview(_library, entry);
        }
        _preview.DetailsChanged += UpdateDetails;
        StageHost.Child = _preview.View;
        UpdateDetails();
    }

    void UpdateHeader(AssetEntry entry) {
        TitleText.Text = entry.Name;
        ToolTip.SetTip(TitleText, entry.Name);
        Title = $"Desuwa · {entry.Name}";

        _updatingFavorite = true;
        FavoriteButton.IsChecked = entry.IsFavorite;
        FavoriteIcon.IconVariant = entry.IsFavorite ? IconVariant.Filled : IconVariant.Regular;
        ToolTip.SetTip(FavoriteButton, entry.IsFavorite ? "取消收藏" : "加入收藏");
        _updatingFavorite = false;

        var parts = new List<string>(2);
        if (entry.Group.Length != 0)
            parts.Add($"分组：{entry.Group}");
        if (entry.Tags.Length != 0)
            parts.Add(string.Join("  ", entry.Tags.Select(t => $"#{t}")));
        TagsText.Text = parts.Count == 0 ? "未分组" : string.Join(" · ", parts);
        ToolTip.SetTip(TagsText, TagsText.Text);

        CreateButton.IsVisible = _create != null && _canCreate?.Invoke(entry) == true;
        UpdateDetails();
    }

    void UpdateDetails() {
        if (_library == null || Current is not { } entry)
            return;
        var kindName = _library.Kind(entry)?.Type.Name ?? "未知类型";
        var path = _library.Resolve(entry.Reference);
        var size = path != null ? FormatFileSize(path, entry.IsDirectory) : null;
        var extra = _preview?.Details;
        var parts = new List<string>(3);
        parts.Add(kindName);
        if (!string.IsNullOrEmpty(extra))
            parts.Add(extra);
        else if (!string.IsNullOrEmpty(size))
            parts.Add(size);
        if (!string.IsNullOrEmpty(extra) && !string.IsNullOrEmpty(size))
            parts.Add(size);
        MetaText.Text = string.Join(" · ", parts);
        ToolTip.SetTip(MetaText, MetaText.Text);
    }

    static string? FormatFileSize(string path, bool directory) {
        try {
            if (directory)
                return null;
            var bytes = new FileInfo(path).Length;
            return bytes switch {
                >= 1073741824 => $"{bytes / 1073741824d:0.#} GB",
                >= 1048576 => $"{bytes / 1048576d:0.#} MB",
                >= 1024 => $"{bytes / 1024d:0.#} KB",
                _ => $"{bytes} B"
            };
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            return null;
        }
    }

    void Step(int delta) {
        if (_items.Count <= 1)
            return;
        _index = (_index + delta + _items.Count) % _items.Count;
        DisplayCurrent();
    }

    void OnPreviewKeyDown(object? sender, KeyEventArgs e) {
        if (e.Key == Key.Escape) {
            e.Handled = true;
            Close();
            return;
        }
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && FocusManager?.GetFocusedElement() is not Button and not TextBox) {
            if (_preview is { CanTogglePlay: true } preview) {
                preview.TogglePlay();
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.PageUp) {
            Step(-1);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.PageDown) {
            Step(1);
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Left or Key.Right && e.KeyModifiers == KeyModifiers.None) {
            if (FocusManager?.GetFocusedElement() is Slider)
                return;
            if (_preview?.HandleKey(e) == true) {
                e.Handled = true;
                return;
            }
            if (_items.Count > 1) {
                Step(e.Key == Key.Left ? -1 : 1);
                e.Handled = true;
            }
        }
    }

    async void OnFavoriteClick(object? sender, RoutedEventArgs e) {
        if (_updatingFavorite || _library == null || Current is not { } entry)
            return;
        var next = FavoriteButton.IsChecked == true;
        try {
            await _library.EditAsync([entry.Reference.AssetId], new AssetEdit(IsFavorite: next), CancellationToken.None);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) {
            MetaText.Text = ex.Message;
        }
    }

    void OnRevealClick(object? sender, RoutedEventArgs e) {
        if (_library == null || Current is not { } entry || _library.Resolve(entry.Reference) is not { } path)
            return;
        try {
            if (entry.IsDirectory) {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            } else {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
        } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) {
            MetaText.Text = $"无法打开位置：{ex.Message}";
        }
    }

    async void OnCreateClick(object? sender, RoutedEventArgs e) {
        if (_create == null || Current is not { } entry)
            return;
        Close();
        await _create(entry);
    }

    void OnPrevClick(object? sender, RoutedEventArgs e) => Step(-1);
    void OnNextClick(object? sender, RoutedEventArgs e) => Step(1);
    void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    void OnDrag(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    void OnResize(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginResizeDrag(WindowEdge.SouthEast, e);
    }

    void DisposePreview() {
        if (_preview != null) {
            _preview.DetailsChanged -= UpdateDetails;
            StageHost.Child = null;
            _preview.Dispose();
            _preview = null;
        }
    }

    void OnWindowClosed(object? sender, EventArgs e) {
        DisposePreview();
        _themeBinding?.Dispose();
        _themeBinding = null;
        if (_library != null) {
            _library.Changed -= OnLibraryChanged;
            _library = null;
        }
    }

    sealed class StaticMessagePreview(string message) : IAssetPreview {
        public Control View { get; } = new TextBlock {
            Text = message, FontSize = 13, Opacity = 0.72, TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        public string? Details => null;
        public event Action? DetailsChanged { add { } remove { } }
        public void Dispose() { }
    }

    sealed class ThumbnailFallbackPreview : IAssetPreview {
        readonly CancellationTokenSource _lifetime = new();
        readonly Grid _root = new();
        readonly Image _image = new() { Stretch = Stretch.Uniform };
        readonly ProgressBar _loading = new() { Width = 140, Height = 3, IsIndeterminate = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _error = new() { Text = "预览不可用，请检查素材文件和插件。", FontSize = 13, Opacity = 0.72, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Bitmap? _bitmap;

        public Control View => _root;
        public string? Details { get; private set; }
        public event Action? DetailsChanged;

        internal ThumbnailFallbackPreview(AssetLibrary library, AssetEntry entry) {
            _root.Children.Add(_image);
            _root.Children.Add(_loading);
            _root.Children.Add(_error);
            _ = LoadAsync(library, entry);
        }

        async Task LoadAsync(AssetLibrary library, AssetEntry entry) {
            try {
                var bitmap = await AssetThumbnails.LoadAsync(library, entry, _lifetime.Token);
                if (_lifetime.IsCancellationRequested) {
                    bitmap?.Dispose();
                    return;
                }
                _loading.IsVisible = false;
                if (bitmap == null) {
                    _error.IsVisible = true;
                    return;
                }
                _bitmap = bitmap;
                _image.Source = bitmap;
                Details = $"{bitmap.PixelSize.Width} × {bitmap.PixelSize.Height}";
                DetailsChanged?.Invoke();
            } catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) {
            }
        }

        public void Dispose() {
            _lifetime.Cancel();
            _lifetime.Dispose();
            _image.Source = null;
            _bitmap?.Dispose();
            _bitmap = null;
        }
    }
}
