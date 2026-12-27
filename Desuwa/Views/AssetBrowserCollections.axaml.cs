using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Desuwa.Framework.Assets;
using Desuwa.Services;
using Desuwa.ViewModels;
using FluentAvalonia.UI.Controls;
using FluentIcons.Common;

namespace Desuwa.Views;

internal sealed record CollectionCard(ResourceReference Source, string Name, string Caption, Icon Glyph,
    AssetTile? Cover, string? Position) {
    public bool HasCover => Cover != null;
    public bool HasPosition => !string.IsNullOrEmpty(Position);
    public string Description => $"{Name}\n{Caption}";
}

// The library, collection picker and ordered member list share the same virtualized cards.
internal sealed partial class AssetBrowserCollections : UserControl {
    readonly AssetLibrary _library;
    readonly ResourceConstraint? _constraint;
    readonly IReadOnlyList<ResourceReference>? _members;
    readonly AssetPageViewModel? _manager;
    readonly Guid? _exclude;
    ResourceCollection? _current;
    AssetThumbnails? _thumbnails;
    CollectionCard[] _cards = [];
    int _index = -1;

    internal ResourceCollection? Selected => (Cards.SelectedItem as CollectionCard)?.Source as ResourceCollection;
    internal int Index => Cards.SelectedIndex;
    internal event Action? SelectionChanged;
    internal event Action? Invoked;

    internal AssetBrowserCollections(AssetLibrary library, ResourceCollection? current = null,
        ResourceConstraint? constraint = null, Guid? exclude = null, IReadOnlyList<ResourceReference>? members = null,
        AssetPageViewModel? manager = null, bool showFolderButton = true) {
        _library = library;
        _current = current;
        _constraint = constraint;
        _exclude = exclude;
        _members = members;
        _manager = manager;
        InitializeComponent();
        Toolbar.IsVisible = members == null;
        Folder.IsVisible = manager == null && showFolderButton;
        InlineCount.IsVisible = manager == null && members == null && !showFolderButton;
        Management.IsVisible = Create.IsVisible = manager != null;
        if (manager != null) {
            Search.PlaceholderText = "搜索集合";
            Create.Click += async (_, _) => await OpenEditorAsync(null);
            Edit.Click += async (_, _) => await OpenEditorAsync(CurrentCollection());
            Duplicate.Click += async (_, _) => {
                if (CurrentCollection() is { } source)
                    await OpenEditorAsync(null, source.Members, source.Name + " 副本");
            };
            Delete.Click += async (_, _) => {
                if (CurrentCollection() is not { } source) return;
                var answer = await new FAContentDialog {
                    Title = "删除集合", Content = $"删除「{source.Name}」？成员素材不会被删除，使用该集合的壁纸将失去引用。",
                    PrimaryButtonText = "删除", CloseButtonText = "取消", DefaultButton = FAContentDialogButton.Close
                }.ShowAsync(manager.Owner);
                if (answer == FAContentDialogResult.Primary)
                    await manager.RunAsync("正在删除集合…", token => library.DeleteCollectionAsync(source.Id, token));
            };
            Invoked += async () => await OpenEditorAsync(CurrentCollection());
        }
        Search.TextChanging += (_, _) => {
            if (Selected is { } selected) _current = selected;
            Filter();
        };
        Cards.SelectionChanged += (_, _) => UpdateActions();
        Cards.KeyDown += (_, e) => {
            if (e.Key == Key.Enter && Index >= 0) {
                e.Handled = true;
                Invoked?.Invoke();
            }
        };
        Loaded += (_, _) => {
            _thumbnails = new AssetThumbnails(library);
            library.Changed += Refresh;
            Rebuild();
        };
        Unloaded += (_, _) => {
            library.Changed -= Refresh;
            _thumbnails?.Dispose();
            _thumbnails = null;
        };
    }

    AssetCollection? CurrentCollection() => Selected is ResourceCollection.Named named
        ? _library.Collections.FirstOrDefault(item => item.Id == named.Id) : null;

    async Task OpenEditorAsync(AssetCollection? source, IReadOnlyList<ResourceReference>? initial = null,
        string? name = null) {
        if (_manager == null) return;
        var editor = new AssetCollectionEditor(_manager.Owner, _library, source, initial, name);
        if (await editor.ShowAsync() is { } id) {
            Search.Text = null;
            _current = new ResourceCollection.Named(id);
            Filter();
        }
    }

    async void ChooseFolder(object? sender, RoutedEventArgs e) => await ChooseFolderAsync();

    internal async Task ChooseFolderAsync() {
        if (TopLevel.GetTopLevel(this) is not { } owner) return;
        using var selected = (await owner.StorageProvider.OpenFolderPickerAsync(new() { Title = "引用外部文件夹" })).FirstOrDefault();
        if (!IsLoaded || selected?.TryGetLocalPath() is not { } path) return;
        Search.Text = null;
        _current = new ResourceCollection.Folder(path);
        Rebuild();
    }

    void InvokeCard(object? sender, TappedEventArgs e) {
        if (Index < 0) return;
        e.Handled = true;
        Invoked?.Invoke();
    }

    void UpdateActions() {
        Edit.IsEnabled = Duplicate.IsEnabled = Delete.IsEnabled = Selected != null;
        SelectionChanged?.Invoke();
    }

    internal void RefreshMembers(int index) {
        _index = index;
        Rebuild();
    }

    void Refresh() {
        if (!Dispatcher.UIThread.CheckAccess()) {
            Dispatcher.UIThread.Post(Refresh);
            return;
        }
        if (Index >= 0) {
            _index = Index;
            _current = Selected;
        }
        Rebuild();
    }

    void Rebuild() {
        if (_thumbnails == null) return;
        var builder = new CollectionCards(_library, _thumbnails, _constraint);
        if (_members != null) {
            _cards = _members.Select((member, i) => builder.Card(member, (i + 1).ToString())).ToArray();
        } else {
            var sources = new List<ResourceCollection>();
            if (_manager == null && _current is ResourceCollection.Folder or ResourceCollection.Snapshot
                or ResourceCollection.Query { Recursive: false } or ResourceCollection.Query { Tag: not null }
                or ResourceCollection.Query { Search: not null }) sources.Add(_current);
            foreach (var item in _library.Collections.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
                if (item.Id != _exclude) sources.Add(new ResourceCollection.Named(item.Id));
            if (_manager == null) {
                sources.Add(new ResourceCollection.Query(null));
                foreach (var group in _library.Groups.OrderBy(g => _library.GroupPath(g.Id), StringComparer.CurrentCultureIgnoreCase))
                    sources.Add(new ResourceCollection.Query(group.Id));
            }
            _cards = sources.Select(source => builder.Card(source)).ToArray();
        }
        Filter();
    }

    void Filter() {
        var text = Search.Text?.Trim();
        var visible = string.IsNullOrEmpty(text) ? _cards : _cards.Where(c =>
            c.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        Cards.ItemsSource = visible;
        InlineCount.Text = $"{visible.Length} 项";
        Cards.SelectedIndex = _members == null ? Array.FindIndex(visible, card => card.Source == _current)
            : Math.Min(_index, visible.Length - 1);
        if (Index >= 0) Cards.ScrollIntoView(Index);
        EmptyPanel.IsVisible = visible.Length == 0;
        Empty.Text = _members != null ? "添加素材、分组或集合，按列表顺序使用" :
            _manager != null && _cards.Length == 0 ? "新建一个集合，在不同壁纸中复用" : "没有匹配的集合或分组";
        UpdateActions();
    }
}

internal sealed class CollectionCards(AssetLibrary library, AssetThumbnails thumbnails, ResourceConstraint? constraint) {
    readonly Dictionary<Guid, AssetCollection> _collections = library.Collections.ToDictionary(c => c.Id);
    readonly Dictionary<Guid, AssetEntry?> _namedCovers = [];
    Dictionary<Guid, AssetEntry>? _groups;

    internal CollectionCard Card(ResourceReference source, string? position = null) {
        var (name, caption, icon) = source switch {
            FileReference.External file => (library.DisplayName(file), file.Path, Icon.Document),
            FileReference.Managed file => (library.DisplayName(file), library.Find(file.AssetId) is { } entry
                ? entry.Group.Length == 0 ? "未分组" : entry.Group : "素材缺失", Icon.Document),
            ResourceCollection.Named named when _collections.TryGetValue(named.Id, out var item) =>
                (item.Name, $"集合 · {item.Members.Count} 项", Icon.Layer),
            ResourceCollection.Named => ("集合缺失", "请重新选择", Icon.Warning),
            ResourceCollection.Query query => (library.Describe(query), query.GroupId == null ? "动态筛选 · 全部素材" :
                query.Recursive ? "分组 · 包含子分组" : "分组 · 仅此分组", Icon.Folder),
            ResourceCollection.Folder folder => (Path.GetFileName(Path.TrimEndingDirectorySeparator(folder.Path)) is { Length: > 0 } leaf
                ? leaf : folder.Path, $"外部文件夹 · {folder.Path}", Icon.Folder),
            ResourceCollection.Snapshot snapshot => (library.Describe(snapshot), "固定清单", Icon.ImageMultiple),
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };
        var cover = Cover(source) is { } first ? new AssetTile(first, first.KindId ?? "", false, thumbnails, "", false) : null;
        return new(source, name, caption, icon, cover, position);
    }

    bool Matches(AssetEntry entry) => constraint == null || constraint.MayAccept(entry.Reference);

    AssetEntry? Cover(ResourceReference source) {
        switch (source) {
            case FileReference.Managed file:
                return library.Find(file.AssetId) is { } entry && Matches(entry) ? entry : null;
            case ResourceCollection.Named named when _collections.TryGetValue(named.Id, out var item):
                if (_namedCovers.TryGetValue(named.Id, out var cached)) return cached;
                _namedCovers[named.Id] = null;
                return _namedCovers[named.Id] = item.Members.Select(Cover).FirstOrDefault(e => e != null);
            case ResourceCollection.Snapshot snapshot:
                return snapshot.Items.Select(Cover).FirstOrDefault(e => e != null);
            case ResourceCollection.Query { Recursive: true, Search: null, Tag: null } query:
                return (_groups ??= GroupCovers()).GetValueOrDefault(query.GroupId ?? Guid.Empty);
            case ResourceCollection.Query query:
                return library.Query(query.GroupId, query.Recursive, query.Tag, query.Search).FirstOrDefault(Matches);
            default:
                return null;
        }
    }

    Dictionary<Guid, AssetEntry> GroupCovers() {
        var groups = library.Groups.ToDictionary(g => g.Id);
        var covers = new Dictionary<Guid, AssetEntry>();
        foreach (var entry in library.Entries) {
            if (!Matches(entry)) continue;
            covers.TryAdd(Guid.Empty, entry);
            var group = entry.GroupId;
            while (group is { } id && covers.TryAdd(id, entry)) group = groups.GetValueOrDefault(id)?.ParentId;
        }
        return covers;
    }
}
