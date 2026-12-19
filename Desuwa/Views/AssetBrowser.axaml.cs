using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Editing;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Views;

internal sealed partial class AssetBrowser : UserControl {
    readonly AssetLibrary _library;
    readonly FileSlotType? _filter;
    readonly HashSet<AssetId> _selected = [];
    AssetThumbnails? _thumbnails;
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
    internal event Action? SelectionChanged;
    internal event Action<AssetEntry>? Invoked;
    internal new event Action? ContextRequested;

    internal AssetBrowser(AssetLibrary library, FileSlotType? filter = null) {
        _library = library;
        _filter = filter;
        InitializeComponent();
        Category.ItemsSource = filter == null
            ? new[] { "全部素材", "已收藏", "最近使用", "素材缺失" }
            : new[] { "全部素材", "已收藏", "最近使用" };
        Category.SelectedIndex = 0;
        if (filter != null) {
            Sort.SelectedIndex = 1;
            Zoom.Value = 112;
        }
        Search.TextChanging += (_, _) => Apply();
        Category.SelectionChanged += (_, _) => {
            if (Category.SelectedIndex == 2 && Sort.SelectedIndex != 1)
                Sort.SelectedIndex = 1;
            else
                Apply();
        };
        foreach (var box in new[] { Group, Kind, Sort })
            box.SelectionChanged += (_, _) => Apply();
        ListMode.IsCheckedChanged += (_, _) => LayoutItems();
        Zoom.ValueChanged += (_, _) => LayoutItems();
        LayoutItems();
        Viewport.AddHandler(KeyDownEvent, Navigate, RoutingStrategies.Tunnel);
        Viewport.AddHandler(PointerWheelChangedEvent, Wheel, RoutingStrategies.Tunnel);
        Viewport.PointerMoved += Drag;
        Viewport.PointerReleased += (_, _) => _press = null;
        Viewport.PointerCaptureLost += (_, _) => _press = null;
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
            library.Changed += Reload;
            Reload();
        };
        Unloaded += (_, _) => {
            library.Changed -= Reload;
            _scan?.Cancel();
            _scan = null;
            _press = null;
            _thumbnails?.Dispose();
            _thumbnails = null;
            Assets.ItemsSource = _items = _catalog = [];
        };
    }

    internal void SetUsage(Func<AssetId, int?>? ownerCount) {
        if (_ownerCount == null && ownerCount != null) {
            Category.ItemsSource = new[] { "全部素材", "已收藏", "最近使用", "素材缺失", "未使用" };
            Category.SelectedIndex = 0;
        }
        _ownerCount = ownerCount;
        if (Category.SelectedIndex == 4)
            Apply();
    }

    internal void Select(AssetId id) {
        _pendingSelection = id;
        if (_scan == null && _catalog.Any(item => item.Id == id))
            Apply();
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
        try {
            if (_catalog.Length == 0)
                Empty.Text = "正在读取素材…";
            var catalog = await Task.Run(() => {
                var result = new List<AssetTile>(entries.Count);
                foreach (var entry in entries) {
                    request.Token.ThrowIfCancellationRequested();
                    if (_filter != null && _filter.IsDirectory != entry.IsDirectory)
                        continue;
                    var path = _library.Resolve(entry.Reference);
                    if (_filter != null && (path == null || !_filter.Accepts(path)))
                        continue;
                    var kind = _library.Kind(entry);
                    var missing = path == null || !((_filter ?? kind?.Type)?.Exists(path) ??
                        (entry.IsDirectory ? Directory.Exists(path) : File.Exists(path)));
                    if (_filter != null && missing)
                        continue;
                    result.Add(new AssetTile(entry, kind?.Type.Name ?? entry.KindId ?? "未知类型", missing, thumbnails));
                }
                return result.ToArray();
            }, request.Token);
            if (request.IsCancellationRequested)
                return;
            _catalog = catalog;
            _updating = true;
            Options(Kind, "全部类型", catalog.Select(item => item.Kind));
            Options(Group, "全部分组", catalog.SelectMany(item => Parents(item.Entry.Group)), "未分组");
            _updating = false;
            Apply(keepPosition: true);
        } catch (OperationCanceledException) when (request.IsCancellationRequested) {
        } finally {
            if (_scan == request)
                _scan = null;
        }
    }

    static IEnumerable<string> Parents(string path) {
        for (var index = path.IndexOf('/'); index >= 0; index = path.IndexOf('/', index + 1))
            yield return path[..index];
        if (path.Length != 0)
            yield return path;
    }

    static void Options(ComboBox box, string all, IEnumerable<string> source, string? ungrouped = null) {
        var previous = box.SelectedItem;
        var options = source.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase);
        box.ItemsSource = ungrouped == null ? options.Prepend(all).ToArray() : options.Prepend(ungrouped).Prepend(all).ToArray();
        box.SelectedItem = previous;
        if (box.SelectedIndex < 0)
            box.SelectedIndex = 0;
    }

    void Apply(bool keepPosition = false) {
        if (_updating)
            return;
        var target = _pendingSelection;
        if (target != null && _catalog.Any(item => item.Id == target)) {
            _updating = true;
            Search.Text = null;
            Category.SelectedIndex = Group.SelectedIndex = Kind.SelectedIndex = 0;
            _updating = false;
            _pendingSelection = null;
        }
        var terms = Search.Text?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var category = Category.SelectedIndex;
        var kind = Kind.SelectedIndex > 0 ? Kind.SelectedItem as string : null;
        var group = Group.SelectedIndex > 1 ? Group.SelectedItem as string : null;
        var ungrouped = Group.SelectedIndex == 1;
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
                ungrouped && entry.Group.Length != 0 || group != null &&
                !entry.Group.Equals(group, StringComparison.OrdinalIgnoreCase) && !entry.Group.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;
            if (terms != null) {
                foreach (var word in terms)
                    if (!entry.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase) &&
                        !entry.Group.Contains(word, StringComparison.CurrentCultureIgnoreCase) &&
                        !HasTag(entry.Tags, word))
                        return false;
            }
            return category switch {
                1 => entry.IsFavorite,
                2 => entry.LastUsedAt != null,
                3 => item.Missing,
                4 => _ownerCount?.Invoke(item.Id) == 0,
                _ => true
            };
        });
        var ordered = Sort.SelectedIndex switch {
            1 => matches.OrderByDescending(tile => tile.Entry.LastUsedAt).ThenByDescending(tile => tile.Entry.AddedAt),
            2 => matches.OrderBy(tile => tile.Name, StringComparer.CurrentCultureIgnoreCase),
            3 => matches.OrderByDescending(tile => tile.Name, StringComparer.CurrentCultureIgnoreCase),
            4 => matches.OrderBy(tile => tile.Entry.AddedAt),
            _ => matches.OrderByDescending(tile => tile.Entry.AddedAt)
        };
        _items = ordered.ToArray();
        Assets.ItemsSource = _items;
        Empty.IsVisible = _items.Length == 0;
        Empty.Text = _catalog.Length == 0 && _filter == null ? "导入文件或拖到这里，开始整理素材" : "没有匹配的素材";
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
        Status.Text = selection.Count == 0 ? $"{_items.Length} 项" : $"{_items.Length} 项 · 已选 {selection.Count} 项";
        if (Selection.SequenceEqual(selection))
            return;
        Selection = selection;
        SelectionChanged?.Invoke();
    }

    void Choose(int index, KeyModifiers modifiers) {
        _cursor = index;
        var additive = _filter == null && modifiers.HasFlag(KeyModifiers.Control);
        if (!additive)
            _selected.Clear();
        if (_filter == null && modifiers.HasFlag(KeyModifiers.Shift) && _anchor >= 0) {
            for (int i = Math.Min(index, _anchor); i <= Math.Max(index, _anchor); i++)
                _selected.Add(_items[i].Id);
        } else {
            _anchor = index;
            if (!_selected.Add(_items[index].Id))
                _selected.Remove(_items[index].Id);
        }
        Publish();
        Reveal();
    }

    void OnTilePressed(object? sender, PointerPressedEventArgs e) {
        _press = null;
        if (sender is not Control { DataContext: AssetTile tile })
            return;
        var index = Array.IndexOf(_items, tile);
        var buttons = e.GetCurrentPoint(this).Properties;
        if (index < 0 || !buttons.IsLeftButtonPressed && !buttons.IsRightButtonPressed)
            return;
        Viewport.Focus();
        if (buttons.IsRightButtonPressed) {
            if (!tile.Selected)
                Choose(index, KeyModifiers.None);
            ContextRequested?.Invoke();
            return;
        }
        Choose(index, e.KeyModifiers);
        if (e.ClickCount == 2 && Selection.Count == 1 && tile.Selected) {
            e.Handled = true;
            Invoked?.Invoke(tile.Entry);
        } else if (_filter == null && Selection.Count == 1 && tile.Selected && !tile.Missing) {
            _press = e;
            _origin = e.GetPosition(this);
        }
    }

    async void Drag(object? sender, PointerEventArgs e) {
        if (_press is not { } press || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
            Selection is not [var entry] || ((Vector)(e.GetPosition(this) - _origin)).Length < 6)
            return;
        _press = null;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(AssetDrag.Format, entry.Reference));
        try {
            if (await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Copy) == DragDropEffects.Copy)
                await _library.MarkUsedAsync(entry.Reference.AssetId, CancellationToken.None);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or COMException) {
            Status.Text = ex.Message;
        }
    }

    void Navigate(object? sender, KeyEventArgs e) {
        if (_items.Length == 0)
            return;
        e.Handled = true;
        switch (e.Key) {
            case Key.A when _filter == null && e.KeyModifiers.HasFlag(KeyModifiers.Control):
                _selected.UnionWith(_items.Select(tile => tile.Id));
                Publish();
                return;
            case Key.Escape when _filter == null:
                _selected.Clear();
                Publish();
                return;
            case Key.Space or Key.Enter when Selection is [var selected]:
                Invoked?.Invoke(selected);
                return;
            case Key.Apps when Selection.Count > 0:
            case Key.F10 when Selection.Count > 0 && e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                ContextRequested?.Invoke();
                return;
        }
        var next = e.Key switch {
            Key.Left => _cursor - 1,
            Key.Right => _cursor + 1,
            Key.Up => _cursor - Columns,
            Key.Down => _cursor < 0 ? 0 : _cursor + Columns,
            Key.Home => 0,
            Key.End => _items.Length - 1,
            _ => (int?)null
        };
        if (next == null)
            e.Handled = false;
        else
            Choose(Math.Clamp(next.Value, 0, _items.Length - 1), e.KeyModifiers & KeyModifiers.Shift);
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

    void LayoutItems() {
        var list = ListMode.IsChecked == true;
        ViewIcon.Icon = list ? FluentIcons.Common.Icon.Grid : FluentIcons.Common.Icon.List;
        Viewport.Classes.Set("list", list);
        GridLayout.MaximumRowsOrColumns = list ? 1 : int.MaxValue;
        GridLayout.MinItemWidth = list ? 1 : Zoom.Value;
        GridLayout.MinItemHeight = Math.Round(list ? Zoom.Value * 0.25 + 32 : Zoom.Value * 0.72 + 52);
        if (_cursor >= 0)
            Dispatcher.UIThread.Post(Reveal, DispatcherPriority.Loaded);
    }
}
