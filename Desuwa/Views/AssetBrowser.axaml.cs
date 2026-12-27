using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Prefabs;
using Desuwa.Services;
using Desuwa.ViewModels;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Views;

internal sealed partial class AssetBrowser : UserControl {
    readonly AssetLibrary _library;
    readonly ScopedAssetServices? _prefabs;
    readonly Action<Guid>? _editPrefab;
    readonly FileSlotType? _filter;
    readonly HashSet<AssetId> _selected = [];
    AssetThumbnails? _thumbnails;
    AssetThumbnails? _bundleThumbnails;
    CancellationTokenSource? _scan;
    AssetTile[] _catalog = [];
    AssetTile[] _items = [];
    Func<AssetId, int?>? _ownerCount;
    AssetId? _pendingSelection;
    int _cursor = -1;
    int _anchor = -1;
    bool _updating;
    PointerPressedEventArgs? _press;
    Point _origin;

    internal IReadOnlyList<AssetEntry> Selection { get; private set; } = [];
    internal IReadOnlyList<AssetEntry> VisibleEntries => Array.ConvertAll(_items, static tile => tile.Entry);

    internal AssetLibrary? ResolveOwnerLibrary(AssetEntry entry) {
        if (_known.TryGetValue(entry.Reference.AssetId, out var tile)) {
            if (tile.IsPrefab)
                return null;
            return tile.BundleAssetLibrary ?? _library;
        }
        return _library.Find(entry.Reference.AssetId) != null ? _library : _prefabs?.Bundle?.Assets.Find(entry.Reference.AssetId) != null ? _prefabs.Bundle.Assets : null;
    }

    internal bool IsGlobalAsset(AssetEntry entry) =>
        entry.KindId is not (PrefabPlugin.ElementTypeId or PrefabPlugin.ModifierTypeId) &&
        (!_known.TryGetValue(entry.Reference.AssetId, out var tile) || (!tile.IsPrefab && !tile.IsSceneBundle));
    internal event Action? SelectionChanged;
    internal event Action<AssetEntry>? Invoked;
    internal new event Action? ContextRequested;

    internal AssetBrowser(AssetLibrary library, FileSlotType? filter = null, AssetPageViewModel? manager = null,
        ScopedAssetServices? prefabs = null, Action<Guid>? editPrefab = null) {
        _library = library;
        _prefabs = prefabs;
        _editPrefab = editPrefab;
        _filter = filter;
        _manager = manager;
        InitializeComponent();
        _tree = new AssetGroupTree(library, manager);
        TreeHost.Child = _tree;
        InitializeNavigation();
        Search.TextChanging += (_, _) => Apply();
        Kind.SelectionChanged += (_, _) => Apply();
        ListMode.IsCheckedChanged += (_, _) => LayoutItems();
        Zoom.ValueChanged += (_, _) => LayoutItems();
        Results.SizeChanged += (_, _) => UpdateTable();
        LayoutItems();
        Viewport.AddHandler(KeyDownEvent, Navigate, RoutingStrategies.Tunnel);
        Viewport.AddHandler(PointerWheelChangedEvent, Wheel, RoutingStrategies.Tunnel);
        InitializeSelection();
        KeyDown += (_, e) => {
            if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control)) {
                Search.Focus();
                Search.SelectAll();
                e.Handled = true;
            } else if (Search.IsFocused && e.Key == Key.Down && _items.Length != 0) {
                Viewport.Focus();
                Choose(0, KeyModifiers.None);
                e.Handled = true;
            }
        };
        Loaded += (_, _) => {
            _thumbnails = new AssetThumbnails(library);
            _bundleThumbnails = _prefabs?.Bundle != null ? new AssetThumbnails(_prefabs.Bundle.Assets) : null;
            library.Changed += Reload;
            if (_prefabs != null) {
                _prefabs.GlobalPrefabs.ListChanged += Reload;
                if (_prefabs.Bundle != null) {
                    _prefabs.Bundle.Prefabs.ListChanged += Reload;
                    _prefabs.Bundle.Assets.Changed += Reload;
                }
            }
            if (_manager != null)
                _manager.RefreshRequested += Rescan;
            Rescan();
        };
        Unloaded += (_, _) => {
            library.Changed -= Reload;
            if (_prefabs != null) {
                _prefabs.GlobalPrefabs.ListChanged -= Reload;
                if (_prefabs.Bundle != null) {
                    _prefabs.Bundle.Prefabs.ListChanged -= Reload;
                    _prefabs.Bundle.Assets.Changed -= Reload;
                }
            }
            if (_manager != null)
                _manager.RefreshRequested -= Rescan;
            CancelSelectionGesture();
            SaveView();
            _scan?.Cancel();
            _scan = null;
            _press = null;
            _thumbnails?.Dispose();
            _thumbnails = null;
            _bundleThumbnails?.Dispose();
            _bundleThumbnails = null;
            _known = [];
            Assets.ItemsSource = _items = _catalog = [];
        };
    }

    internal void SetUsage(Func<AssetId, int?>? ownerCount) {
        _ownerCount = ownerCount;
        if (_category == 4 && _scan == null)
            Apply();
    }

    internal void Select(AssetId id) {
        _pendingSelection = id;
        if (_scan == null && _catalog.Any(item => item.Id == id))
            Apply();
    }

    Dictionary<AssetId, AssetTile> _known = [];

    void Rescan() {
        _known = [];
        Reload();
    }

    static string DescribeSize(string path, bool directory, CancellationToken token) {
        try {
            long bytes = 0;
            if (directory) {
                foreach (var file in new DirectoryInfo(path).EnumerateFiles()) {
                    token.ThrowIfCancellationRequested();
                    bytes += file.Length;
                }
            } else {
                bytes = new FileInfo(path).Length;
            }
            return bytes switch {
                >= 1073741824 => $"{bytes / 1073741824d:0.#} GiB",
                >= 1048576 => $"{bytes / 1048576d:0.#} MiB",
                >= 1024 => $"{bytes / 1024d:0.#} KiB",
                _ => $"{bytes} B"
            };
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            return "—";
        }
    }

    async void Reload() {
        if (!Dispatcher.UIThread.CheckAccess()) {
            Dispatcher.UIThread.Post(Reload);
            return;
        }
        if (_thumbnails is not { } thumbnails)
            return;
        _scan?.Cancel();
        using var request = _scan = new CancellationTokenSource();
        var entries = _library.Entries;
        var known = _known;
        try {
            if (_catalog.Length == 0)
                Empty.Text = "正在读取素材…";
            var catalog = await Task.Run(async () => {
                var result = new Dictionary<AssetId, AssetTile>(entries.Count);
                foreach (var entry in entries) {
                    request.Token.ThrowIfCancellationRequested();
                    if (_filter != null && _filter.IsDirectory != entry.IsDirectory)
                        continue;
                    if (known.TryGetValue(entry.Reference.AssetId, out var old) && old.Entry.KindId == entry.KindId &&
                        old.Entry.Reference == entry.Reference) {
                        result.Add(old.Id, new AssetTile(entry, old.Kind, old.Missing, thumbnails, old.FileSize, old.Playable));
                        continue;
                    }
                    var path = _library.Resolve(entry.Reference);
                    if (_filter != null && (path == null || !_filter.Accepts(path)))
                        continue;
                    var kind = _library.Kind(entry);
                    var missing = path == null || !((_filter ?? kind?.Type)?.Exists(path) ??
                        (entry.IsDirectory ? Directory.Exists(path) : File.Exists(path)));
                    if (_filter != null && missing)
                        continue;
                    if (_filter?.Constraint is { } constraint) {
                        try {
                            if (await constraint.CheckAsync(new FileReference.External(path!), null, request.Token).ConfigureAwait(false) != ConstraintResult.Accepted)
                                continue;
                        } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException) {
                            continue;
                        }
                    }
                    var size = missing ? "缺失" : DescribeSize(path!, entry.IsDirectory, request.Token);
                    result.Add(entry.Reference.AssetId, new AssetTile(entry, kind?.Type.Name ?? entry.KindId ?? "未知类型", missing, thumbnails,
                        size, kind?.IsPlayable == true));
                }

                // Merge scene-bundle assets and prefabs into the unified asset browser when unfiltered.
                if (_filter == null && _prefabs != null) {
                    if (_prefabs.Bundle != null && _bundleThumbnails is { } bundleThumbs) {
                        var bundleAssets = _prefabs.Bundle.Assets;
                        foreach (var entry in bundleAssets.Entries) {
                            request.Token.ThrowIfCancellationRequested();
                            if (result.ContainsKey(entry.Reference.AssetId))
                                continue;
                            var path = bundleAssets.Resolve(entry.Reference);
                            var kind = bundleAssets.Kind(entry);
                            var missing = path == null || !(kind?.Type.Exists(path) ??
                                (entry.IsDirectory ? Directory.Exists(path) : File.Exists(path)));
                            var size = missing ? "缺失" : DescribeSize(path!, entry.IsDirectory, request.Token);
                            result.Add(entry.Reference.AssetId, new AssetTile(entry, kind?.Type.Name ?? entry.KindId ?? "未知类型",
                                missing, bundleThumbs, size, kind?.IsPlayable == true) {
                                IsSceneBundle = true,
                                BundleAssetLibrary = bundleAssets
                            });
                        }
                    }

                    foreach (var row in _prefabs.ListPrefabs()) {
                        request.Token.ThrowIfCancellationRequested();
                        var assetId = new AssetId(row.Id);
                        if (result.ContainsKey(assetId))
                            continue;
                        var groupName = row.Source switch {
                            PrefabSource.SceneBundle => "当前壁纸",
                            PrefabSource.Plugin => "插件预置 · 只读",
                            _ => "我的预置库"
                        };
                        bool modifier = row.Kind == PrefabKind.Modifier;
                        var synth = new AssetEntry(
                            new FileReference.Managed(assetId, PrefabSerializer.FileExtension),
                            row.Name, IsDirectory: false, KindId: modifier ? PrefabPlugin.ModifierTypeId : PrefabPlugin.ElementTypeId, IsFavorite: false,
                            Tags: ["预置"], GroupId: null, Group: groupName,
                            AddedAt: row.UpdatedAt ?? DateTimeOffset.UnixEpoch, LastUsedAt: null);
                        result.Add(assetId, new AssetTile(synth, modifier ? "修饰器预置" : "元素预置", false, thumbnails, "预置", false) {
                            PrefabId = row.Id,
                            PrefabSource = row.Source,
                            PrefabOwner = row.IsReadOnly ? null : row.Source == PrefabSource.SceneBundle
                                ? _prefabs.Bundle?.Prefabs : _prefabs.GlobalPrefabs,
                            IsSceneBundle = row.Source == PrefabSource.SceneBundle
                        });
                    }
                }

                return result;
            }, request.Token);
            if (request.IsCancellationRequested)
                return;
            _known = catalog;
            _catalog = catalog.Values.ToArray();
            _updating = true;
            var previous = Kind.SelectedItem as string ?? _view.Kind;
            Kind.ItemsSource = _catalog.Select(tile => tile.Kind).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.CurrentCultureIgnoreCase).Prepend("全部类型").ToArray();
            Kind.SelectedItem = previous;
            if (Kind.SelectedIndex < 0)
                Kind.SelectedIndex = 0;
            RefreshNavigation();
            _updating = false;
            Apply(keepPosition: true);
            RestoreScroll();
        } catch (OperationCanceledException) when (request.IsCancellationRequested) {
        } finally {
            if (_scan == request)
                _scan = null;
        }
    }

    void Apply(bool keepPosition = false) {
        if (_updating)
            return;
        CancelSelectionGesture();
        var target = _pendingSelection;
        if (target != null && _catalog.Any(item => item.Id == target)) {
            _updating = true;
            Search.Text = null;
            Kind.SelectedIndex = 0;
            _category = 0;
            _group = null;
            UpdateNavigation();
            _updating = false;
            _pendingSelection = null;
            _view = _view with { Scroll = 0 };
        }
        var terms = Search.Text?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var kind = Kind.SelectedIndex > 0 ? Kind.SelectedItem as string : null;
        var group = _group == null ? null : _library.GroupPath(_group);
        var prefix = group + "/";
        static bool HasTag(string[] tags, string word) {
            foreach (var tag in tags)
                if (tag.Contains(word, StringComparison.CurrentCultureIgnoreCase))
                    return true;
            return false;
        }
        var matches = _catalog.Where(item => {
            var entry = item.Entry;
            if (kind != null && !kind.Equals(item.Kind, StringComparison.OrdinalIgnoreCase) ||
                _category == -1 && _group == null && entry.GroupId != null || group != null &&
                !entry.Group.Equals(group, StringComparison.OrdinalIgnoreCase) && !entry.Group.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;
            if (terms != null) {
                foreach (var word in terms)
                    if (!entry.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase) &&
                        !entry.Group.Contains(word, StringComparison.CurrentCultureIgnoreCase) &&
                        !HasTag(entry.Tags, word))
                        return false;
            }
            return _category switch {
                1 => entry.IsFavorite,
                2 => entry.LastUsedAt != null,
                3 => item.Missing,
                4 => _ownerCount?.Invoke(item.Id) == 0,
                5 => item.IsSceneBundle,
                _ => true
            };
        });
        var ordered = _sort switch {
            1 => matches.OrderByDescending(tile => tile.Entry.LastUsedAt).ThenByDescending(tile => tile.Entry.AddedAt),
            2 => matches.OrderBy(tile => tile.Name, StringComparer.CurrentCultureIgnoreCase),
            3 => matches.OrderByDescending(tile => tile.Name, StringComparer.CurrentCultureIgnoreCase),
            4 => matches.OrderBy(tile => tile.Entry.AddedAt),
            _ => matches.OrderByDescending(tile => tile.Entry.AddedAt)
        };
        _items = ordered.ToArray();
        Assets.ItemsSource = _items;
        Empty.IsVisible = _items.Length == 0;
        Empty.Text = _manager != null && string.IsNullOrWhiteSpace(Search.Text) && kind == null && (_category == -1 || _catalog.Length == 0)
            ? "导入文件或拖到这里，开始整理素材" : "没有匹配的素材";
        if (!keepPosition)
            Viewport.Offset = default;
        _cursor = _anchor = Array.FindIndex(_items, tile => target != null ? tile.Id == target : _selected.Contains(tile.Id));
        if (target != null && _cursor >= 0) {
            Choose(_cursor, KeyModifiers.None);
            Dispatcher.UIThread.Post(Reveal, DispatcherPriority.Loaded);
        } else {
            _selected.IntersectWith(_items.Select(tile => tile.Id));
            Publish();
        }
    }

    void Publish() {
        var selection = new List<AssetEntry>(_selected.Count);
        foreach (var tile in _items) {
            tile.Selected = _selected.Contains(tile.Id);
            if (tile.Selected)
                selection.Add(tile.Entry);
        }
        ItemCount.Text = $"{_items.Length} 项";
        Status.Text = selection.Count == 0 ? SortNames[_sort] : $"已选 {selection.Count} 项";
        if (Selection.SequenceEqual(selection))
            return;
        Selection = selection;
        SelectionChanged?.Invoke();
    }

    FAUniformGridLayout GridLayout => (FAUniformGridLayout)Assets.Layout!;
    int Columns => ListMode.IsChecked == true ? 1 : Math.Max(1, (int)((Assets.Bounds.Width + 6) / (GridLayout.MinItemWidth + 6)));

    void Reveal() {
        if (_cursor < 0 || _cursor >= _items.Length)
            return;
        var top = _cursor / Columns * (GridLayout.MinItemHeight + 6);
        var bottom = top + GridLayout.MinItemHeight;
        var viewport = Viewport.Viewport.Height;
        var current = Viewport.Offset.Y;
        if (top < current || bottom > current + viewport)
            Viewport.Offset = new Vector(0, top < current ? top : bottom - viewport);
    }

    void Wheel(object? sender, PointerWheelEventArgs e) {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control))
            return;
        e.Handled = true;
        Zoom.Value = Math.Clamp(Zoom.Value + e.Delta.Y * 12, Zoom.Minimum, Zoom.Maximum);
    }

    void UpdateTable() {
        ListHeader.IsVisible = ListMode.IsChecked == true && Results.Bounds.Width >= 450;
        Viewport.Classes.Set("table", ListHeader.IsVisible);
    }

    void LayoutItems() {
        var list = ListMode.IsChecked == true;
        ViewIcon.Icon = list ? FluentIcons.Common.Icon.Grid : FluentIcons.Common.Icon.List;
        Viewport.Classes.Set("list", list);
        UpdateTable();
        GridLayout.MaximumRowsOrColumns = list ? 1 : int.MaxValue;
        GridLayout.MinItemWidth = list ? 1 : Zoom.Value;
        GridLayout.MinItemHeight = Math.Round(list ? Zoom.Value * 0.25 + 32 : Zoom.Value * 0.72 + 52);
        if (_cursor >= 0)
            Dispatcher.UIThread.Post(Reveal, DispatcherPriority.Loaded);
    }
}
