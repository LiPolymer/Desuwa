using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desuwa.Editor;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Prefabs;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Views;

internal sealed record AssetMove(AssetLibrary Library, AssetId[] Ids) {
    internal static DataFormat<AssetMove> Format { get; } = DataFormat.CreateInProcessFormat<AssetMove>("Desuwa.AssetMove");
}

internal sealed partial class AssetBrowser {
    AssetTile? _pressedTile;
    Point _marqueePoint;
    AssetId[] _marqueeBase = [];
    (int Columns, int Left, int Top, int Right, int Bottom) _marqueeCells;
    DispatcherTimer? _autoScroll;

    void InitializeSelection() {
        Viewport.PointerPressed += OnEmptyPressed;
        Viewport.PointerMoved += Drag;
        Viewport.PointerReleased += OnSelectionReleased;
        Viewport.PointerCaptureLost += (_, e) => {
            if (_press?.Pointer == e.Pointer)
                CancelSelectionGesture();
        };
        Viewport.ScrollChanged += (_, _) => {
            if (SelectionBox.IsVisible)
                UpdateMarquee();
        };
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

    void ClearSelection() {
        _cursor = _anchor = -1;
        if (_selected.Count == 0)
            return;
        _selected.Clear();
        Publish();
    }

    void OnEmptyPressed(object? sender, PointerPressedEventArgs e) {
        if (!e.GetCurrentPoint(Viewport).Properties.IsLeftButtonPressed ||
            e.Source is Visual source && source.FindAncestorOfType<ScrollBar>(includeSelf: true) != null)
            return;
        CancelSelectionGesture();
        Viewport.Focus();
        if (_filter != null || !e.KeyModifiers.HasFlag(KeyModifiers.Control))
            ClearSelection();
        if (_filter == null && _items.Length != 0 && e.Pointer.Type != PointerType.Touch)
            BeginSelectionGesture(e, null);
    }

    void OnTilePressed(object? sender, PointerPressedEventArgs e) {
        if (sender is not Control { DataContext: AssetTile tile })
            return;
        var index = Array.IndexOf(_items, tile);
        var buttons = e.GetCurrentPoint(this).Properties;
        if (index < 0 || !buttons.IsLeftButtonPressed && !buttons.IsRightButtonPressed)
            return;
        e.Handled = true;
        CancelSelectionGesture();
        Viewport.Focus();
        if (buttons.IsRightButtonPressed) {
            if (!tile.Selected)
                Choose(index, KeyModifiers.None);
            if (tile.IsPrefab)
                ShowPrefabContextMenu(tile, atPointer: true);
            else if (tile.IsSceneBundle && tile.BundleAssetLibrary is { } bundleLib)
                ShowSceneBundleAssetMenu(tile, bundleLib, atPointer: true);
            else
                ContextRequested?.Invoke();
            return;
        }
        // A plain press on a multi-selection may be the start of a batch drag.
        if (!tile.Selected || Selection.Count == 1 || e.KeyModifiers != KeyModifiers.None || e.ClickCount == 2)
            Choose(index, e.KeyModifiers);
        if (e.ClickCount == 2 && Selection.Count == 1 && tile.Selected) {
            if (tile.IsPrefab)
                InvokePrefab(tile);
            else
                Invoked?.Invoke(tile.Entry);
        } else if (_filter == null && tile.Selected) {
            BeginSelectionGesture(e, tile);
        }
    }

    void ShowSceneBundleAssetMenu(AssetTile tile, AssetLibrary bundleLib, bool atPointer) {
        var menu = new FAMenuFlyout();
        var promote = new FAMenuFlyoutItem {
            Text = "保存到我的素材库",
            IconSource = new FluentIconSource { Icon = FluentGlyph.Save }
        };
        promote.Click += async (_, _) => {
            menu.Hide();
            if (bundleLib.Resolve(tile.Entry.Reference) is not { } path)
                return;
            try {
                if (tile.Entry.IsDirectory) {
                    var members = Directory.EnumerateFiles(path)
                        .OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal)
                        .ToArray();
                    await _library.ImportAlbumAsync(tile.Entry.Name, members, CancellationToken.None);
                } else {
                    await _library.ImportAsync(path, CancellationToken.None);
                }
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Status.Text = ex.Message;
            }
        };
        menu.Items.Add(promote);
        menu.ShowAt(this, atPointer);
    }

    async void RenamePrefabAsync(AssetTile tile) {
        if (tile.PrefabId is not { } id || tile.PrefabOwner is not { } lib)
            return;
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner == null)
            return;
        var input = new TextBox { Text = tile.Name, MaxLength = 128 };
        var dialog = new FAContentDialog {
            Title = "重命名预置",
            Content = input,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Primary,
            IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text)
        };
        input.TextChanging += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        input.AttachedToVisualTree += (_, _) => {
            input.Focus();
            input.SelectAll();
        };
        var res = await dialog.ShowAsync(owner);
        if (res == FAContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
            lib.Rename(id, input.Text);
    }

    void InvokePrefab(AssetTile tile) {
        if (tile.PrefabId is not { } id)
            return;
        if (tile.PrefabSource == PrefabSource.Plugin) {
            if (_prefabs != null && TopLevel.GetTopLevel(this) is Window owner)
                _ = PrefabActions.CopyPluginPrefabAsync(_prefabs, id, owner);
        } else if (tile.IsModifierPrefab) {
            if (_prefabs != null && TopLevel.GetTopLevel(this) is Window owner)
                _ = ModifierPrefabEditor.EditAsync(owner, _prefabs, id);
        } else {
            _editPrefab?.Invoke(id);
        }
    }

    void ShowPrefabContextMenu(AssetTile tile, bool atPointer) {
        if (tile.PrefabId is not { } id)
            return;
        var menu = new FAMenuFlyout();
        FAMenuFlyoutItem Add(string text, FluentGlyph glyph, Action click) {
            var item = new FAMenuFlyoutItem { Text = text, IconSource = new FluentIconSource { Icon = glyph } };
            item.Click += (_, _) => { menu.Hide(); click(); };
            menu.Items.Add(item);
            return item;
        }
        if (tile.PrefabSource == PrefabSource.Plugin) {
            Add("另存副本…", FluentGlyph.Save, () => InvokePrefab(tile));
            menu.ShowAt(this, atPointer);
            return;
        }
        if (tile.PrefabOwner is not { } lib)
            return;
        if (tile.IsModifierPrefab || _editPrefab != null)
            Add("编辑预置", FluentGlyph.Edit, () => InvokePrefab(tile));
        Add("重命名…", FluentGlyph.Rename, () => RenamePrefabAsync(tile));
        if (tile.PrefabSource == PrefabSource.SceneBundle && _prefabs != null) {
            Add("保存到我的预置库", FluentGlyph.Save, async () => {
                await ScopedAssetServices.PromotePrefabClosureToGlobalAsync(
                    id, _prefabs.Bundle, _prefabs.GlobalAssets, _prefabs.GlobalPrefabs, CancellationToken.None);
            });
        }
        menu.Items.Add(new FAMenuFlyoutSeparator());
        Add("删除", FluentGlyph.Delete, async () => {
            var owner = TopLevel.GetTopLevel(this) as Window;
            if (owner == null) return;
            var res = await new FAContentDialog {
                Title = "删除预置",
                Content = $"确定要删除预置「{tile.Name}」吗？引用此预置的实例将显示为缺失。",
                PrimaryButtonText = "删除",
                CloseButtonText = "取消",
                DefaultButton = FAContentDialogButton.Close
            }.ShowAsync(owner);
            if (res == FAContentDialogResult.Primary)
                lib.Delete(id);
        });
        menu.ShowAt(this, atPointer);
    }

    void BeginSelectionGesture(PointerPressedEventArgs e, AssetTile? tile) {
        e.Handled = true;
        e.Pointer.Capture(Viewport);
        _press = e;
        _pressedTile = tile;
        _origin = e.GetPosition(Viewport);
        if (tile == null)
            _origin += Viewport.Offset;
    }

    void CancelSelectionGesture() {
        if (_press is not { } press)
            return;
        _press = null;
        _pressedTile = null;
        _marqueeBase = [];
        _marqueeCells = default;
        _autoScroll?.Stop();
        SelectionBox.IsVisible = false;
        if (press.Pointer.Captured == Viewport)
            press.Pointer.Capture(null);
    }

    void OnSelectionReleased(object? sender, PointerReleasedEventArgs e) {
        if (_press is not { } press || e.Pointer != press.Pointer)
            return;
        var tile = _pressedTile;
        if (SelectionBox.IsVisible) {
            _marqueePoint = e.GetPosition(Viewport);
            UpdateMarquee();
        }
        CancelSelectionGesture();
        if (tile != null && Selection.Count > 1 && press.KeyModifiers == KeyModifiers.None)
            Choose(Array.IndexOf(_items, tile), KeyModifiers.None);
    }

    async void Drag(object? sender, PointerEventArgs e) {
        if (_press is not { } press || e.Pointer != press.Pointer || !e.GetCurrentPoint(Viewport).Properties.IsLeftButtonPressed)
            return;
        var point = e.GetPosition(Viewport);
        if (_pressedTile is not { } tile) {
            if (!SelectionBox.IsVisible) {
                if (((Vector)(point + Viewport.Offset - _origin)).Length < 4)
                    return;
                _marqueeBase = [.. _selected];
                SelectionBox.IsVisible = true;
            }
            _marqueePoint = point;
            UpdateMarquee();
            return;
        }
        if (((Vector)(point - _origin)).Length < 6)
            return;
        CancelSelectionGesture();
        if (tile.IsPrefab && tile.PrefabId is { } dragPrefabId) {
            var pItem = new DataTransferItem();
            pItem.Set(PrefabDrag.Format, new PrefabDragData(dragPrefabId, tile.Name));
            var pData = new DataTransfer();
            pData.Add(pItem);
            try {
                await DragDrop.DoDragDropAsync(press, pData, DragDropEffects.Copy);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or COMException) {
                Status.Text = ex.Message;
            }
            return;
        }
        var copy = !tile.Missing && (Selection.Count == 1 || _manager == null);
        if (!copy && _manager == null)
            return;
        // AssetDrag.Read requires a single item, even when it also supports a group move.
        var item = new DataTransferItem();
        var effects = DragDropEffects.None;
        if (_manager != null) {
            var movableIds = _items.Where(t => _selected.Contains(t.Id) && !t.IsPrefab && !t.IsSceneBundle)
                .Select(t => t.Id).ToArray();
            if (movableIds.Length > 0) {
                item.Set(AssetMove.Format, new AssetMove(_library, movableIds));
                effects |= DragDropEffects.Move;
            }
        }
        if (copy) {
            item.Set(AssetDrag.Format, tile.Entry.Reference);
            effects |= DragDropEffects.Copy;
        }
        var data = new DataTransfer();
        data.Add(item);
        try {
            if (await DragDrop.DoDragDropAsync(press, data, effects) == DragDropEffects.Copy && copy)
                await (tile.BundleAssetLibrary ?? _library).MarkUsedAsync(tile.Id, CancellationToken.None);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or COMException) {
            Status.Text = ex.Message;
        }
    }

    void UpdateMarquee() {
        var size = Viewport.Viewport;
        var offset = Viewport.Offset;
        var end = new Point(Math.Clamp(_marqueePoint.X, 0, size.Width), Math.Clamp(_marqueePoint.Y, 0, size.Height));
        var box = new Rect(_origin, end + offset).Normalize();
        var visible = box.Translate(-offset).Intersect(new Rect(size));
        SelectionBox.Margin = new Thickness(visible.X, visible.Y, 0, 0);
        SelectionBox.Width = visible.Width;
        SelectionBox.Height = visible.Height;

        var edge = Math.Min(24, size.Height / 3);
        if (end.Y < edge && offset.Y > 0 || end.Y > size.Height - edge && offset.Y < Viewport.ScrollBarMaximum.Y) {
            if (_autoScroll == null) {
                _autoScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(24) };
                _autoScroll.Tick += (_, _) => {
                    var step = _marqueePoint.Y < Viewport.Viewport.Height / 2 ? -18 : 18;
                    Viewport.Offset = new Vector(0, Math.Clamp(Viewport.Offset.Y + step, 0, Viewport.ScrollBarMaximum.Y));
                };
            }
            _autoScroll.Start();
        } else {
            _autoScroll?.Stop();
        }

        // Work in content coordinates so unrealized rows remain selected while scrolling.
        var columns = Columns;
        var dx = GridLayout.MinColumnSpacing;
        var dy = GridLayout.MinRowSpacing;
        var pitchX = (Assets.Bounds.Width + dx) / columns;
        var pitchY = GridLayout.MinItemHeight + dy;
        var left = (int)((box.Left + dx) / pitchX);
        var top = (int)((box.Top + dy) / pitchY);
        var right = Math.Min(columns, (int)Math.Ceiling(box.Right / pitchX));
        var bottom = (int)Math.Ceiling(box.Bottom / pitchY);
        var cells = (columns, left, top, right, bottom);
        if (_marqueeCells == cells)
            return;
        _marqueeCells = cells;
        _selected.Clear();
        _selected.UnionWith(_marqueeBase);
        _cursor = _anchor = -1;
        for (var row = top; row < bottom; row++) {
            var limit = Math.Min(_items.Length, row * columns + right);
            for (var index = row * columns + left; index < limit; index++) {
                if (_anchor < 0)
                    _anchor = index;
                _cursor = index;
                _selected.Add(_items[index].Id);
            }
        }
        Publish();
    }

    async void Navigate(object? sender, KeyEventArgs e) {
        if (_items.Length == 0)
            return;
        e.Handled = true;
        switch (e.Key) {
            case Key.A when _filter == null && e.KeyModifiers.HasFlag(KeyModifiers.Control):
                CancelSelectionGesture();
                _selected.UnionWith(_items.Select(tile => tile.Id));
                Publish();
                return;
            case Key.Escape when _filter == null && (_press != null || _selected.Count != 0):
                CancelSelectionGesture();
                ClearSelection();
                return;
            case Key.F2 when Selection is [var entry]:
                if (_known.TryGetValue(entry.Reference.AssetId, out var renameTile) && renameTile.IsPrefab) {
                    RenamePrefabAsync(renameTile);
                } else if (_manager != null && IsGlobalAsset(entry)) {
                    await _manager.RenameAsync(entry);
                }
                return;
            case Key.Space or Key.Enter when Selection is [var selected]:
                if (_known.TryGetValue(selected.Reference.AssetId, out var invokeTile) && invokeTile.IsPrefab) {
                    InvokePrefab(invokeTile);
                } else {
                    Invoked?.Invoke(selected);
                }
                return;
            case Key.Apps when Selection.Count > 0:
            case Key.F10 when Selection.Count > 0 && e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                if (Selection is [var ctxEntry] && _known.TryGetValue(ctxEntry.Reference.AssetId, out var ctxTile)) {
                    if (ctxTile.IsPrefab) {
                        ShowPrefabContextMenu(ctxTile, atPointer: false);
                        return;
                    }
                    if (ctxTile.IsSceneBundle && ctxTile.BundleAssetLibrary is { } bLib) {
                        ShowSceneBundleAssetMenu(ctxTile, bLib, atPointer: false);
                        return;
                    }
                }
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
        else {
            CancelSelectionGesture();
            Choose(Math.Clamp(next.Value, 0, _items.Length - 1), e.KeyModifiers & KeyModifiers.Shift);
        }
    }
}
