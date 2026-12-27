using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Desuwa.Framework.Assets;
using Desuwa.Views;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Services;

internal sealed partial class AssetPickerService {
    string Group(Guid? id) => id == null ? "全部素材" : library.GroupPath(id) is { Length: > 0 } name ? name : "分组已删除";

    public string Describe(ResourceCollection source) => source switch {
        ResourceCollection.Folder folder => $"外部文件夹 · {folder.Path}",
        ResourceCollection.Query query => string.Join(" · ", new[] { Group(query.GroupId), query.Tag, query.Search }.Where(s => !string.IsNullOrEmpty(s))),
        ResourceCollection.Snapshot snapshot => $"有序清单 · {snapshot.Items.Length} 项",
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };

    public async Task<ResourceCollection?> PickCollectionAsync(TopLevel owner, ResourceConstraint constraint, ResourceCollection? current, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var mode = new ComboBox { ItemsSource = new[] { "素材分组与筛选", "有序清单", "外部文件夹" },
            SelectedIndex = current switch { ResourceCollection.Snapshot => 1, ResourceCollection.Folder => 2, _ => 0 },
            HorizontalAlignment = HorizontalAlignment.Stretch };
        var query = current as ResourceCollection.Query;
        Guid?[] ids = [null, .. library.Groups.Select(g => (Guid?)g.Id).OrderBy(Group)];
        var group = new ComboBox { ItemsSource = ids.Select(Group).ToArray(), SelectedIndex = Array.IndexOf(ids, query?.GroupId),
            PlaceholderText = "分组已删除，请重新选择", HorizontalAlignment = HorizontalAlignment.Stretch };
        var recursive = new CheckBox { Content = "包含子分组", IsChecked = query?.Recursive ?? true };
        var tag = new TextBox { PlaceholderText = "标签（可选）", Text = query?.Tag };
        var search = new TextBox { PlaceholderText = "名称包含…（可选）", Text = query?.Search };
        var summary = new TextBlock { Opacity = .7 };
        var freeze = new Button { Content = "转为有序清单" };
        var dynamicPanel = new StackPanel { Spacing = 8, Children = { group, recursive, tag, search, summary, freeze } };
        var folder = new TextBlock { Text = (current as ResourceCollection.Folder)?.Path, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var browse = new Button { Content = "选择文件夹…" };
        var folders = new StackPanel { Spacing = 8, Children = { folder, browse, new TextBlock { Text = "跟随当前目录中的文件变化，不包含子目录。", Opacity = .7 } } };
        var items = current is ResourceCollection.Snapshot list ? list.Items.ToList() : new List<FileReference>();
        var rows = new ListBox { Height = Math.Clamp(owner.Bounds.Height - 340, 110, 220) };
        var add = new Button { Content = "从素材库添加…" };
        var local = new Button { Content = "本地文件…" };
        var up = new Button { Content = "上移" };
        var down = new Button { Content = "下移" };
        var remove = new Button { Content = "移除" };
        var repeat = new Button { Content = "重复" };
        var manual = new StackPanel { Spacing = 8, Children = {
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { add, local } }, rows,
            new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { up, down, repeat, remove } } } };
        var content = new StackPanel { Spacing = 12, Width = Math.Clamp(owner.Bounds.Width - 112, 260, 440),
            Children = { mode, dynamicPanel, manual, folders } };
        var browser = new AssetBrowser(library, constraint.Files) { AllowMultiple = true, Width = content.Width,
            Height = Math.Clamp(owner.Bounds.Height - 250, 170, 420) };
        var dialog = new FAContentDialog { Title = $"选择{constraint.Name}集合", Content = content,
            PrimaryButtonText = "确定", CloseButtonText = "取消" };
        static string? Filter(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        ResourceCollection.Query Recipe() => new(ids[group.SelectedIndex], recursive.IsChecked == true, Filter(tag.Text), Filter(search.Text));
        void Sync() {
            dynamicPanel.IsVisible = mode.SelectedIndex == 0;
            manual.IsVisible = mode.SelectedIndex == 1;
            folders.IsVisible = mode.SelectedIndex == 2;
            recursive.IsEnabled = group.SelectedIndex > 0;
            freeze.IsEnabled = group.SelectedIndex >= 0;
            if (dynamicPanel.IsVisible && group.SelectedIndex >= 0)
                summary.Text = $"当前匹配 {library.Query(Recipe()).Count(constraint.MayAccept)} 项 · 随素材库更新";
            else summary.Text = null;
            int i = rows.SelectedIndex;
            up.IsEnabled = i > 0;
            down.IsEnabled = i >= 0 && i < items.Count - 1;
            remove.IsEnabled = repeat.IsEnabled = i >= 0;
            dialog.IsPrimaryButtonEnabled = mode.SelectedIndex switch {
                0 => group.SelectedIndex >= 0, 1 => items.Count > 0, _ => !string.IsNullOrEmpty(folder.Text) };
        }
        void Refresh(int index) {
            rows.ItemsSource = items.Select((item, i) => $"{i + 1}.  {library.DisplayName(item)}").ToArray();
            rows.SelectedIndex = Math.Min(index, items.Count - 1);
            Sync();
        }
        void Move(int delta) {
            int i = rows.SelectedIndex;
            (items[i], items[i + delta]) = (items[i + delta], items[i]);
            Refresh(i + delta);
        }
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        remove.Click += (_, _) => { int i = rows.SelectedIndex; items.RemoveAt(i); Refresh(i); };
        repeat.Click += (_, _) => { int i = rows.SelectedIndex; items.Insert(i, items[i]); Refresh(i + 1); };
        freeze.Click += (_, _) => {
            items.Clear();
            items.AddRange(library.Query(Recipe()).Where(constraint.MayAccept));
            mode.SelectedIndex = 1;
            Refresh(0);
        };
        mode.SelectionChanged += (_, _) => Sync();
        group.SelectionChanged += (_, _) => Sync();
        recursive.IsCheckedChanged += (_, _) => Sync();
        rows.SelectionChanged += (_, _) => Sync();
        tag.TextChanged += (_, _) => Sync();
        search.TextChanged += (_, _) => Sync();
        browse.Click += async (_, _) => {
            using var selected = (await owner.StorageProvider.OpenFolderPickerAsync(new() { Title = "选择外部文件夹" })).FirstOrDefault();
            if (selected?.TryGetLocalPath() is { } path) folder.Text = path;
            Sync();
        };
        local.Click += async (_, _) => {
            foreach (var file in await owner.StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = true, FileTypeFilter = [constraint.Files.Filter] })) {
                using (file) if (file.TryGetLocalPath() is { } path && constraint.Files.Accepts(path)) items.Add(new FileReference.External(path));
            }
            Refresh(items.Count - 1);
        };
        void ShowBrowser(bool show) {
            dialog.Content = show ? browser : content;
            dialog.PrimaryButtonText = show ? "添加所选" : "确定";
            dialog.CloseButtonText = show ? "返回" : "取消";
            if (show) dialog.IsPrimaryButtonEnabled = browser.Selection.Count > 0;
            else Refresh(items.Count - 1);
        }
        add.Click += (_, _) => ShowBrowser(true);
        browser.SelectionChanged += () => {
            if (dialog.Content == browser) dialog.IsPrimaryButtonEnabled = browser.Selection.Count > 0;
        };
        dialog.PrimaryButtonClick += (_, e) => {
            if (dialog.Content != browser) return;
            e.Cancel = true;
            items.AddRange(browser.Selection.Select(entry => entry.Reference));
            ShowBrowser(false);
        };
        dialog.CloseButtonClick += (_, e) => {
            if (dialog.Content != browser) return;
            e.Cancel = true;
            ShowBrowser(false);
        };
        Refresh(0);
        try {
            if (await dialog.ShowAsync(owner).WaitAsync(token) != FAContentDialogResult.Primary) return null;
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            dialog.Hide();
            throw;
        }
        return mode.SelectedIndex switch {
            0 => Recipe(), 1 => new ResourceCollection.Snapshot([.. items]), _ => new ResourceCollection.Folder(folder.Text!) };
    }
}
