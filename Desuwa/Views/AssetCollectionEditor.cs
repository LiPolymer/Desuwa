using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Desuwa.Framework.Assets;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Views;

internal sealed class AssetCollectionEditor {
    readonly Window _owner;
    readonly AssetLibrary _library;
    readonly Guid? _id;
    readonly List<ResourceReference> _members;
    readonly FAContentDialog _dialog = new();
    readonly TextBox _name = new() { PlaceholderText = "集合名称", MaxLength = 128 };
    readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    readonly Grid _main = new() { RowDefinitions = new("Auto,Auto,*,Auto,Auto"), RowSpacing = 6 };
    readonly AssetBrowserCollections _rows;
    readonly Button _up = Tool(Icon.ArrowUp, "上移");
    readonly Button _down = Tool(Icon.ArrowDown, "下移");
    readonly Button _repeat = Tool(Icon.Copy, "重复");
    readonly Button _remove = Tool(Icon.Delete, "移除");
    readonly Button _filter = new() { Content = "编辑筛选" };
    Action? _accept;
    CancellationTokenSource? _saving;
    Guid? _saved;
    int Index => _rows.Index;

    internal AssetCollectionEditor(Window owner, AssetLibrary library, AssetCollection? source,
        IReadOnlyList<ResourceReference>? initial, string? name) {
        _owner = owner;
        _library = library;
        _id = source?.Id;
        _members = [.. source?.Members ?? initial ?? []];
        _name.Text = source?.Name ?? name;
        AutomationProperties.SetName(_name, "集合名称");
        _main.Width = Math.Clamp(owner.Bounds.Width - 112, 260, 464);
        _main.Height = Math.Clamp(owner.Bounds.Height - 232, 260, 480);
        _rows = new AssetBrowserCollections(library, members: _members);
        _rows.SelectionChanged += Update;
        _rows.Invoked += () => { if (_filter.IsVisible) EditFilter(); };
        _name.TextChanging += (_, _) => Update();
        var files = new Button { Content = "添加素材" };
        var sources = new Button { Content = "分组 / 集合" };
        var local = new Button { Content = "本地文件…" };
        files.Click += (_, _) => AddFiles();
        sources.Click += (_, _) => AddSource();
        local.Click += async (_, _) => {
            foreach (var file in await owner.StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = true })) {
                using (file) if (file.TryGetLocalPath() is { } path) _members.Add(new FileReference.External(path));
            }
            _rows.RefreshMembers(_members.Count - 1);
        };
        _up.Click += (_, _) => Move(-1);
        _down.Click += (_, _) => Move(1);
        _repeat.Click += (_, _) => {
            int i = Index;
            _members.Insert(i + 1, _members[i]);
            _rows.RefreshMembers(i + 1);
        };
        _remove.Click += (_, _) => {
            int i = Index;
            _members.RemoveAt(i);
            _rows.RefreshMembers(i);
        };
        _filter.Click += (_, _) => EditFilter();
        AddRow(_name);
        AddRow(new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { files, sources, local } });
        AddRow(_rows);
        AddRow(new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { _up, _down, _repeat, _remove, _filter } });
        AddRow(_error);
        _dialog.PrimaryButtonClick += async (_, e) => {
            e.Cancel = true;
            if (_accept != null) {
                _accept();
                Main(_members.Count - 1);
            } else if (_saving == null) {
                await SaveAsync();
            }
        };
        _dialog.CloseButtonClick += (_, e) => {
            if (_accept == null) return;
            e.Cancel = true;
            Main(Index);
        };
        Main(_members.Count - 1);
    }

    static Button Tool(Icon glyph, string label) {
        var button = new Button { Content = new FluentIcon { Icon = glyph, FontSize = 16 }, Width = 32, Height = 32,
            Padding = default, HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(button, label);
        AutomationProperties.SetName(button, label);
        return button;
    }

    void AddRow(Control control) {
        Grid.SetRow(control, _main.Children.Count);
        _main.Children.Add(control);
    }

    internal async Task<Guid?> ShowAsync() {
        try {
            await _dialog.ShowAsync(_owner);
            return _saved;
        } finally {
            _saving?.Cancel();
        }
    }

    async Task SaveAsync() {
        using var request = _saving = new CancellationTokenSource();
        _main.IsEnabled = _dialog.IsPrimaryButtonEnabled = false;
        try {
            _saved = await _library.SaveCollectionAsync(_id, _name.Text!.Trim(), _members, request.Token);
            if (!request.IsCancellationRequested) _dialog.Hide(FAContentDialogResult.Primary);
        } catch (OperationCanceledException) when (request.IsCancellationRequested) {
        } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or InvalidOperationException or ArgumentException) {
            _error.Text = ex.Message;
            _error.IsVisible = true;
        } finally {
            _saving = null;
            _main.IsEnabled = true;
            Update();
        }
    }

    void Update() {
        var i = Index;
        _up.IsEnabled = i > 0;
        _down.IsEnabled = i >= 0 && i < _members.Count - 1;
        _repeat.IsEnabled = _remove.IsEnabled = i >= 0;
        _filter.IsVisible = i >= 0 && i < _members.Count && _members[i] is ResourceCollection.Query;
        if (_accept == null) _dialog.IsPrimaryButtonEnabled = _saving == null && _members.Count > 0 && !string.IsNullOrWhiteSpace(_name.Text);
    }

    void Move(int delta) {
        int i = Index;
        (_members[i], _members[i + delta]) = (_members[i + delta], _members[i]);
        _rows.RefreshMembers(i + delta);
    }

    void Main(int index) {
        _accept = null;
        _dialog.Title = _id == null ? "新建集合" : "编辑集合";
        _dialog.Content = _main;
        _dialog.PrimaryButtonText = "保存";
        _dialog.CloseButtonText = "取消";
        _rows.RefreshMembers(index);
        Update();
    }

    void Page(string title, Control content, Action accept) {
        _accept = accept;
        content.Width = _main.Width;
        content.Height = _main.Height;
        _dialog.Title = title;
        _dialog.Content = content;
        _dialog.PrimaryButtonText = "添加所选";
        _dialog.CloseButtonText = "返回";
        _dialog.IsPrimaryButtonEnabled = false;
    }

    void AddFiles() {
        var browser = new AssetBrowser(_library, pickMembers: true);
        Page("从素材库添加", browser, () => _members.AddRange(browser.Selection.Select(e => e.Reference)));
        browser.SelectionChanged += () => {
            if (_dialog.Content == browser) _dialog.IsPrimaryButtonEnabled = browser.Selection.Count > 0;
        };
        browser.Invoked += entry => {
            _members.Add(entry.Reference);
            Main(_members.Count - 1);
        };
    }

    void AddSource() {
        var browser = new AssetBrowserCollections(_library, exclude: _id);
        Page("添加分组、集合或文件夹", browser, () => _members.Add(browser.Selected!));
        browser.SelectionChanged += () => {
            if (_dialog.Content == browser) _dialog.IsPrimaryButtonEnabled = browser.Selected != null;
        };
        browser.Invoked += () => {
            _members.Add(browser.Selected!);
            Main(_members.Count - 1);
        };
    }

    void EditFilter() {
        int i = Index;
        var query = (ResourceCollection.Query)_members[i];
        var recursive = new CheckBox { Content = "包含子分组", IsChecked = query.Recursive, IsVisible = query.GroupId != null };
        var tag = new TextBox { PlaceholderText = "标签（可选）", Text = query.Tag };
        var search = new TextBox { PlaceholderText = "名称包含…（可选）", Text = query.Search };
        var summary = new TextBlock { Opacity = .7 };
        var freeze = new Button { Content = "转为固定素材清单" };
        static string? Term(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        ResourceCollection.Query Recipe() => new(query.GroupId, recursive.IsChecked == true, Term(tag.Text), Term(search.Text));
        void Count() {
            var count = _library.Query(Recipe()).Count();
            summary.Text = $"当前匹配 {count} 项 · 随素材库更新";
            freeze.IsEnabled = count > 0;
        }
        recursive.IsCheckedChanged += (_, _) => Count();
        tag.TextChanged += (_, _) => Count();
        search.TextChanged += (_, _) => Count();
        freeze.Click += (_, _) => {
            var files = _library.Query(Recipe()).ToArray();
            if (files.Length == 0) { Count(); return; }
            _members.RemoveAt(i);
            _members.InsertRange(i, files);
            Main(i);
        };
        Count();
        Page("编辑动态筛选", new ScrollViewer { Content = new StackPanel { Spacing = 8, Children = {
            new TextBlock { Text = query.GroupId == null ? "全部素材" : _library.GroupPath(query.GroupId), TextWrapping = TextWrapping.Wrap },
            recursive, tag, search, summary, freeze
        } } }, () => _members[i] = Recipe());
        _dialog.PrimaryButtonText = "应用";
        _dialog.IsPrimaryButtonEnabled = true;
    }
}
