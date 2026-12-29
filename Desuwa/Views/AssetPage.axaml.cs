using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Services;
using Desuwa.ViewModels;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Views;

public partial class AssetPage : UserControl {
    internal IServiceProvider? ApplicationServices { get; init; }
    AssetPageViewModel? _model;
    AssetBrowser? _browser;
    ScopedAssetServices? _scoped;
    AssetPreviewWindow? _preview;
    bool _wide;
    CancellationTokenSource? _loading;
    Bitmap? _thumbnail;
    AssetId? _displayed;

    AssetEntry? _editing;
    string _savedTags = "";

    public AssetPage() {
        InitializeComponent();
        DetailName.TextChanging += (_, _) => UpdateEditActions();
        DetailTags.TextChanging += (_, _) => UpdateEditActions();
    }

    protected override void OnLoaded(RoutedEventArgs e) {
        base.OnLoaded(e);
        if (DataContext is not AssetPageViewModel model)
            return;
        _model = model;
        _scoped = model.Prefabs != null ? new ScopedAssetServices(null, model.Library, model.Prefabs, ApplicationServices) : null;
        _browser = new AssetBrowser(model.Library, manager: model, prefabs: _scoped);
        _browser.SelectionChanged += ShowSelection;
        _browser.Invoked += Preview;
        _browser.ContextRequested += ShowContextMenu;
        BrowserHost.Child = _browser;
        if (CollectionsToggle.IsChecked == true)
            CollectionHost.Child = new AssetBrowserCollections(model.Library, manager: model);
        model.Dependencies.Changed += RefreshDependencies;
        model.Dependencies.Start();
        RefreshDependencies();
        LayoutPanes();
    }

    protected override void OnUnloaded(RoutedEventArgs e) {
        if (_model != null) {
            _model.IsDragOver = false;
            _model.Dependencies.Changed -= RefreshDependencies;
            _model.Dependencies.Stop();
            _model = null;
        }
        if (_browser != null) {
            _browser.SelectionChanged -= ShowSelection;
            _browser.Invoked -= Preview;
            _browser.ContextRequested -= ShowContextMenu;
            BrowserHost.Child = null;
            _browser = null;
        }
        CollectionHost.Child = null;
        _preview?.Close();
        _preview = null;
        _scoped?.Dispose();
        _scoped = null;
        _editing = null;
        ClearThumbnail();
        base.OnUnloaded(e);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e) {
        base.OnSizeChanged(e);
        var wide = e.NewSize.Width >= 900;
        if (wide == _wide)
            return;
        _wide = wide;
        DetailToggle.IsChecked = wide;
        LayoutPanes();
    }

    void SwitchSource(object? sender, RoutedEventArgs e) {
        if (sender == CollectionsToggle)
            ExternalToggle.IsChecked = false;
        else
            CollectionsToggle.IsChecked = false;
        if (CollectionsToggle.IsChecked == true && _model is { } model)
            CollectionHost.Child = new AssetBrowserCollections(model.Library, manager: model);
        else
            CollectionHost.Child = null;
        LayoutPanes();
        if (ExternalPanel.IsVisible && _model != null)
            ShowExternal(_model.Dependencies);
    }
    void ToggleDetail(object? sender, RoutedEventArgs e) => LayoutPanes();
    void CloseDetails(object? sender, RoutedEventArgs e) {
        DetailToggle.IsChecked = false;
        LayoutPanes();
    }

    void LayoutPanes() {
        var external = ExternalToggle.IsChecked == true;
        ExternalPanel.IsVisible = external;
        CollectionHost.IsVisible = CollectionsToggle.IsChecked == true;
        ImportActions.IsVisible = !CollectionHost.IsVisible;
        Managed.IsVisible = DetailToggle.IsVisible = !external && !CollectionHost.IsVisible;
        if (_model != null)
            _model.IsManagedVisible = Managed.IsVisible;
        Details.Width = _wide ? 320 : double.NaN;
        Details.BorderThickness = _wide ? new Thickness(1, 0, 0, 0) : default;
        Grid.SetColumn(Details, _wide ? 1 : 0);
        Grid.SetColumnSpan(Details, _wide ? 1 : 2);
        ShowSelection();
    }

    void RefreshDependencies() {
        if (_model == null || _browser == null)
            return;
        var index = _model.Dependencies;
        _browser.SetUsage(index.OwnerCount);
        IndexNotice.Text = index.Notice ?? (index.IsComplete ? "可拖入文件或文件夹以导入" : "引用检查尚未完成，暂不能确认未使用的素材。");
        ToolTip.SetTip(IndexNotice, IndexNotice.Text);
        ExternalToggle.Content = $"外部引用 ({index.External.Count})";
        if (ExternalPanel.IsVisible)
            ShowExternal(index);
        ShowSelection();
    }

    void ShowExternal(AssetDependencyIndex index) {
        var selected = ExternalList.SelectedItems!.OfType<ExternalAssetRow>().Select(r => (r.Path, r.Use.Type)).ToHashSet();
        var rows = index.External.Select(use => new ExternalAssetRow(use)).ToArray();
        ExternalList.ItemsSource = rows;
        if (selected.Count != 0) {
            foreach (var row in rows) {
                if (selected.Contains((row.Path, row.Use.Type)))
                    ExternalList.SelectedItems!.Add(row);
            }
        }
        ExternalEmpty.IsVisible = index.External.Count == 0;
        ExternalEmpty.Text = index.IsComplete ? "没有外部引用" : "尚未发现外部引用";
        ManageAll.IsEnabled = index.External.Count > 0;
        UpdateExternalSelection();
    }

    void ExternalSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateExternalSelection();

    void UpdateExternalSelection() {
        var count = ExternalList.SelectedItems!.Count;
        ManageSelected.IsEnabled = count > 0;
        ExternalSummary.Text = $"已选择 {count} 项";
    }

    async void ConvertSelected(object? sender, RoutedEventArgs e) {
        if (_model != null)
            await _model.ManageAsync(ExternalList.SelectedItems!.Cast<ExternalAssetRow>().Select(r => r.Use).ToArray());
    }

    async void ConvertAll(object? sender, RoutedEventArgs e) {
        if (_model != null)
            await _model.ManageAsync(_model.Dependencies.External.ToArray());
    }

    void Preview(AssetEntry entry) {
        if (_model == null || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        if (_preview == null) {
            var preview = new AssetPreviewWindow();
            _preview = preview;
            preview.Closed += (_, _) => {
                if (_preview == preview)
                    _preview = null;
            };
        }
        _preview.ShowFor(owner, _model.Library, entry, _browser?.VisibleEntries, _model.CanCreate, _model.CreateAsync);
    }

    void OnThumbnailPressed(object? sender, PointerPressedEventArgs e) {
        if (_editing != null && e.GetCurrentPoint(ThumbnailFrame).Properties.IsLeftButtonPressed) {
            e.Handled = true;
            Preview(_editing);
        }
    }

    async void CreateWallpaper(object? sender, RoutedEventArgs e) {
        if (_model != null && _browser?.Selection is [var entry])
            await _model.CreateAsync(entry);
    }

    void ShowContextMenu() => ShowActions(_browser!, true);
    void OpenActions(object? sender, RoutedEventArgs e) => ShowActions((Control)sender!, false);

    void ShowActions(Control target, bool atPointer) {
        if (_model is not { IsBusy: false } model || _browser?.Selection is not { Count: > 0 } selection)
            return;
        var entries = selection.Where(_browser.IsGlobalAsset).ToArray();
        if (entries.Length == 0)
            return;
        var menu = new FAMenuFlyout();
        void Add(string label, Func<Task> action) {
            var item = new FAMenuFlyoutItem { Text = label };
            item.Click += async (_, _) => {
                menu.Hide();
                await action();
            };
            menu.Items.Add(item);
        }
        if (entries is [var entry]) {
            Add("预览", () => {
                Preview(entry);
                return Task.CompletedTask;
            });
            if (model.CanCreate(entry))
                Add("创建壁纸", () => model.CreateAsync(entry));
            Add("重命名…", () => model.RenameAsync(entry));
            menu.Items.Add(new FAMenuFlyoutSeparator());
        }
        var favorite = entries.Any(e => !e.IsFavorite);
        Add(favorite ? "加入收藏" : "取消收藏", () => model.FavoriteAsync(entries, favorite));
        Add("编辑标签…", () => model.TagsAsync(entries));
        Add("用所选素材新建集合…", async () => {
            var editor = new AssetCollectionEditor(model.Owner, model.Library, null,
                entries.Select(entry => (ResourceReference)entry.Reference).ToArray(), null);
            await editor.ShowAsync();
        });
        Add("移动到分组…", () => model.GroupAsync(entries));
        Add("导出…", () => model.ExportAsync(entries));
        menu.Items.Add(new FAMenuFlyoutSeparator());
        Add("从素材库移除…", () => model.RemoveAsync(entries));
        menu.ShowAt(target, atPointer);
    }

    bool NameChanged => DetailName.Text != _editing?.Name;
    bool TagsChanged => DetailTags.Text != _savedTags;

    void UpdateEditActions() => EditActions.IsVisible = _editing != null && (NameChanged || TagsChanged);

    string PrefabHint(AssetEntry entry) {
        var info = _scoped?.Describe(entry.Reference.AssetId.Value);
        var usage = entry.KindId == DesuwaFrameworkPlugin.PrefabModifierTypeId
            ? "从编辑器素材库拖到修饰器栈，或在「添加修饰器」中使用。" + (info?.IsReadOnly == false ? "双击编辑预置。" : "") : "从编辑器素材库拖到桌面创建实例。";
        return info is { IsReadOnly: true }
            ? $"{info.Name}\n插件预置 · 只读 · {info.PluginKey}\n{info.Description}\n{usage}\n右键另存可编辑副本，已有实例仍引用插件。"
            : $"{entry.Name}\n我的预置库\n{usage}\n右键重命名或删除。";
    }

    void SetEditor(AssetEntry entry, bool reset = false) {
        if (!reset && ReferenceEquals(_editing, entry))
            return;
        // Refreshes can arrive mid-edit, including after changing the favorite or group.
        var replace = reset || _editing?.Reference.AssetId != entry.Reference.AssetId;
        var keepName = !replace && NameChanged;
        var keepTags = !replace && TagsChanged;
        _editing = entry;
        _savedTags = string.Join("，", entry.Tags);
        if (!keepName)
            DetailName.Text = entry.Name;
        if (!keepTags)
            DetailTags.Text = _savedTags;
        UpdateEditActions();
    }

    void EditorKeyDown(object? sender, KeyEventArgs e) {
        if (!EditActions.IsVisible || e.Key is not (Key.Enter or Key.Escape))
            return;
        e.Handled = true;
        if (e.Key == Key.Enter)
            SaveDetails(sender, e);
        else
            ResetDetails(sender, e);
    }

    void ResetDetails(object? sender, RoutedEventArgs e) {
        if (_editing != null)
            SetEditor(_editing, reset: true);
    }

    async void SaveDetails(object? sender, RoutedEventArgs e) {
        if (_model is not { } model || _editing is not { } entry || !EditActions.IsVisible)
            return;
        var id = entry.Reference.AssetId;
        var name = NameChanged ? DetailName.Text ?? "" : null;
        var tags = TagsChanged ? DetailTags.Text ?? "" : null;
        if (await model.SaveDetailsAsync(id, name, tags) && _model == model && _editing?.Reference.AssetId == id &&
            model.Library.Find(id) is { } saved)
            SetEditor(saved, reset: true);
    }

    async void ToggleFavorite(object? sender, RoutedEventArgs e) {
        if (_model != null && _editing != null) {
            await _model.FavoriteAsync([_editing], !_editing.IsFavorite);
            ShowSelection();
        }
    }

    async void PickGroup(object? sender, RoutedEventArgs e) {
        if (_model != null && _browser?.Selection is { Count: > 0 } selected) {
            var entries = selected.Where(_browser.IsGlobalAsset).ToArray();
            if (entries.Length > 0)
                await _model.GroupAsync(entries);
        }
    }

    void ShowSelection() {
        if (_model == null || _browser == null)
            return;
        var selected = _browser.Selection;
        var globalEntries = selected.Where(_browser.IsGlobalAsset).ToArray();
        SelectionActions.IsVisible = Managed.IsVisible && globalEntries.Length > 0;
        CreateButton.IsVisible = selected is [var item] && _browser.IsGlobalAsset(item) && _model.CanCreate(item);
        DetailToggle.IsEnabled = _wide || selected.Count != 0;
        if (!DetailToggle.IsEnabled)
            DetailToggle.IsChecked = false;
        Details.IsVisible = Managed.IsVisible && DetailToggle.IsChecked == true;
        MainColumn.IsVisible = _wide || !Details.IsVisible;
        var isSinglePrefab = selected is [var prefabItem] && prefabItem.KindId is DesuwaFrameworkPlugin.PrefabElementTypeId or DesuwaFrameworkPlugin.PrefabModifierTypeId;
        var entry = !isSinglePrefab && selected is [var single] ? _model.Library.Find(single.Reference.AssetId) : null;
        if (_editing?.Reference.AssetId != entry?.Reference.AssetId)
            _editing = null;
        if (!Managed.IsVisible || !Details.IsVisible) {
            ClearThumbnail();
            return;
        }
        Single.IsVisible = DetailFavorite.IsVisible = entry != null;
        DetailHint.IsVisible = entry == null;
        MoveSelection.IsVisible = globalEntries.Length > 1;
        DetailTitle.Text = isSinglePrefab ? "预置详情" : selected.Count > 1 ? $"已选择 {selected.Count} 项" : "素材详情";
        if (entry == null) {
            ClearThumbnail();
            DetailHint.Text = isSinglePrefab
                ? PrefabHint(selected[0])
                : selected.Count > 1 ? "可批量整理、导出或移除素材。" : "选择素材以查看详情和引用位置。";
            return;
        }
        SetEditor(entry);
        DetailFavoriteOutline.IsVisible = !entry.IsFavorite;
        DetailFavoriteFilled.IsVisible = entry.IsFavorite;
        ToolTip.SetTip(DetailFavorite, entry.IsFavorite ? "取消收藏" : "加入收藏");
        DetailGroup.Text = entry.Group.Length == 0 ? "未分组" : entry.Group;
        ToolTip.SetTip(DetailGroup, DetailGroup.Text);
        var id = entry.Reference.AssetId;
        var index = _model.Dependencies;
        var uses = index.Uses(id);
        var kind = _model.Library.Kind(entry);
        Metadata.Text = $"{kind?.Type.Name ?? "缺少插件"}\n添加：{entry.AddedAt.LocalDateTime:g}\n最近使用：{entry.LastUsedAt?.LocalDateTime.ToString("g") ?? "暂无记录"}";
        ReferenceCount.Text = index.OwnerCount(id) is { } count
            ? $"{(index.IsComplete ? "" : "已知 ")}{count} 个壁纸 · {uses.Count} 处引用" : "引用壁纸（未确认）";
        References.Text = uses.Count == 0 ? (index.IsComplete ? "没有壁纸使用此素材" : "尚未发现引用") : ExternalAssetRow.Format(uses);
        if (_displayed != id) {
            ClearThumbnail();
            _displayed = id;
            LoadThumbnail(_model.Library, entry);
        }
    }

    void ClearThumbnail() {
        _displayed = null;
        _loading?.Cancel();
        _loading = null;
        Thumbnail.Source = null;
        ThumbnailFrame.IsVisible = false;
        _thumbnail?.Dispose();
        _thumbnail = null;
    }

    async void LoadThumbnail(AssetLibrary library, AssetEntry entry) {
        using var loading = new CancellationTokenSource();
        _loading = loading;
        try {
            var bitmap = await AssetThumbnails.LoadAsync(library, entry, loading.Token);
            if (loading.IsCancellationRequested) {
                bitmap?.Dispose();
                return;
            }
            _thumbnail = bitmap;
            Thumbnail.Source = bitmap;
            ThumbnailFrame.IsVisible = bitmap != null;
        } catch (OperationCanceledException) when (loading.IsCancellationRequested) {
        } finally {
            if (_loading == loading)
                _loading = null;
        }
    }
}
