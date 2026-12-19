using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Services;
using Desuwa.Views;
using FluentAvalonia.UI.Controls;

namespace Desuwa.ViewModels;

internal sealed class ExternalAssetRow(ExternalUse use) {
    internal ExternalUse Use => use;
    public string Path => use.Path;
    public string Label => $"{System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path))} · {use.Type.Name}";
    public string References => Format(use.Uses);

    internal static string Format(IReadOnlyList<AssetUse> uses) => string.Join("\n", uses.Select(u =>
        $"{u.SceneName} › {(string.IsNullOrWhiteSpace(u.ElementName) ? u.ElementId.ToString("N")[..8] : u.ElementName)} › {u.SlotName}"));
}

public sealed partial class AssetPageViewModel : ViewModelBase {
    internal AssetLibrary Library { get; }
    internal AssetDependencyIndex Dependencies { get; }
    internal Window Owner => _owner;
    internal Guid? CurrentGroup { get; set; }
    internal event Action? RefreshRequested;
    readonly PluginRegistry _registry;
    readonly Window _owner;
    readonly Action<AssetEntry> _createWallpaper;

    internal AssetPageViewModel(AssetLibrary library, PluginRegistry registry, AssetDependencyIndex dependencies,
        Window owner, Action<AssetEntry> createWallpaper) {
        Library = library;
        Dependencies = dependencies;
        _registry = registry;
        _owner = owner;
        _createWallpaper = createWallpaper;
    }

    CancellationTokenSource? _operation;

    [ObservableProperty]
    public partial bool IsDragOver { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial string? Progress { get; private set; }
    public bool IsBusy => Progress != null;

    [ObservableProperty]
    public partial string? Notice { get; private set; }

    [RelayCommand]
    void Cancel() => _operation?.Cancel();

    [RelayCommand]
    void Dismiss() => Notice = null;

    [RelayCommand]
    Task RefreshAsync() => RunAsync("正在刷新素材和引用…", token => {
        RefreshRequested?.Invoke();
        return Dependencies.RefreshAsync(token);
    });

    static bool Expected(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or InvalidOperationException or NotSupportedException or ArgumentException;

    internal async Task<bool> RunAsync(string progress, Func<CancellationToken, Task> run) {
        if (IsBusy)
            return false;
        Notice = null;
        using var operation = new CancellationTokenSource();
        _operation = operation;
        Progress = progress;
        try {
            await run(operation.Token);
            return true;
        } catch (OperationCanceledException) when (operation.IsCancellationRequested) {
            Notice = "操作已取消。已完成的更改已保留。";
        } catch (Exception ex) when (Expected(ex)) {
            Notice = ex.Message;
        } finally {
            _operation = null;
            Progress = null;
        }
        return false;
    }

    [RelayCommand]
    Task PickFilesAsync() => RunAsync("选择素材…", async token => {
        var groupId = CurrentGroup;
        var filters = _registry.FileAssets.Where(k => !k.Type.IsDirectory).Select(k => k.Type.Filter).ToArray();
        var all = new FilePickerFileType("所有支持的素材") {
            Patterns = filters.SelectMany(f => f.Patterns ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
        };
        var files = await _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = "导入素材", AllowMultiple = true, FileTypeFilter = [all, .. filters]
        });
        string[] paths;
        try {
            paths = files.Select(f => f.TryGetLocalPath() ?? throw new IOException("仅支持本地文件。")).ToArray();
        } finally {
            foreach (var file in files)
                file.Dispose();
        }
        if (paths.Length > 0)
            await ImportAsync(paths, groupId, token);
    });

    async Task<string?> PickFolderAsync(string title) {
        var folders = await _owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        using var folder = folders.FirstOrDefault();
        return folder == null ? null : folder.TryGetLocalPath() ?? throw new IOException("仅支持本地文件夹。");
    }

    [RelayCommand]
    Task ImportFolderAsync() => RunAsync("选择文件夹…", async token => {
        var groupId = CurrentGroup;
        if (await PickFolderAsync("导入文件夹") is { } path)
            await ImportAsync([path], groupId, token);
    });

    internal Task DropAsync(string[] paths) => DropAsync(paths, CurrentGroup);

    internal Task DropAsync(string[] paths, Guid? groupId) =>
        RunAsync("正在准备导入…", token => ImportAsync(paths, groupId, token));

    FileSlotType? FileType(string path) => _registry.FileAssets.FirstOrDefault(k => !k.Type.IsDirectory && k.Type.Accepts(path))?.Type;

    async Task ImportAsync(string[] paths, Guid? groupId, CancellationToken token) {
        var folders = await Task.Run(() => paths.Where(path => {
            token.ThrowIfCancellationRequested();
            return Directory.Exists(path);
        }).ToHashSet(StringComparer.OrdinalIgnoreCase), token);
        FileSlotType? album = null;
        if (folders.Count > 0) {
            var types = _registry.FileAssets.Where(k => k.Type.IsDirectory).Select(k => k.Type).ToArray();
            if (types.Length > 0) {
                var select = new ComboBox { ItemsSource = types.Select(t => t.Name).ToArray(), SelectedIndex = 0,
                    IsVisible = types.Length > 1 };
                var result = await new FAContentDialog {
                    Title = "如何导入文件夹？",
                    Content = new StackPanel { Spacing = 10, Children = {
                        Description($"共 {folders.Count} 个文件夹。每个文件夹可保存为一个合集，或将支持的文件分别导入。仅复制当前层级，不包含子文件夹。"),
                        Description("合集类型：" + (types.Length == 1 ? types[0].Name : "")), select
                    } },
                    PrimaryButtonText = "保存为合集", SecondaryButtonText = "逐个导入", CloseButtonText = "取消"
                }.ShowAsync(_owner);
                if (result == FAContentDialogResult.Primary)
                    album = types[select.SelectedIndex];
                else if (result != FAContentDialogResult.Secondary)
                    return;
            }
        }
        IReadOnlyList<string> items = paths;
        if (folders.Count != 0 && album == null) {
            Progress = "正在扫描文件夹…";
            items = await Task.Run(() => paths.SelectMany<string, string>(path => folders.Contains(path)
                ? Directory.EnumerateFiles(path).Where(file => {
                    token.ThrowIfCancellationRequested();
                    return FileType(file) != null;
                }).Order(StringComparer.OrdinalIgnoreCase)
                : [path]).ToArray(), token);
        }
        if (items.Count == 0)
            throw new IOException("未找到支持的素材文件。");
        await BatchAsync("导入", items, path => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), async path => {
            var type = folders.Contains(path) ? album : FileType(path);
            if (type == null)
                throw new IOException("没有支持此文件的插件。");
            await AssetImport.ImportAsync(Library, path, type, token, groupId);
        }, token);
    }

    async Task BatchAsync<T>(string verb, IReadOnlyList<T> items, Func<T, string> name, Func<T, Task> process,
        CancellationToken token) {
        int failed = 0;
        string? firstError = null;
        for (var i = 0; i < items.Count; i++) {
            token.ThrowIfCancellationRequested();
            var item = items[i];
            Progress = $"正在{verb} {i + 1}/{items.Count} · {name(item)}";
            try {
                await process(item);
            } catch (Exception ex) when (Expected(ex)) {
                failed++;
                firstError ??= $"{name(item)}：{ex.Message}";
            }
        }
        Notice = $"已{verb} {items.Count - failed} 项。" + (failed == 0 ? "" : $"{failed} 项失败。{firstError}");
    }

    internal Task ExportAsync(AssetEntry[] entries) => RunAsync("选择导出位置…", async token => {
        if (await PickFolderAsync("导出到文件夹") is { } directory)
            await BatchAsync("导出", entries, e => e.Name, e => Library.ExportAsync(e.Reference.AssetId, directory, token), token);
    });

    internal bool CanCreate(AssetEntry entry) => Library.Kind(entry) is { } kind && _registry.FileScenes.Any(f => f.Type == kind.Type);

    internal Task CreateAsync(AssetEntry entry) => RunAsync("正在创建壁纸…", async token => {
        _createWallpaper(entry);
        await Library.MarkUsedAsync(entry.Reference.AssetId, token);
    });

    static TextBlock Description(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    internal Task PreviewAsync(AssetEntry entry) => RunAsync("正在加载预览…", async token => {
        using var bitmap = await AssetThumbnails.LoadAsync(Library, entry, token);
        token.ThrowIfCancellationRequested();
        if (bitmap == null)
            throw new IOException("预览不可用，请检查素材文件和插件。");
        await new FAContentDialog {
            Title = entry.Name,
            Content = new Image { Source = bitmap, Stretch = Stretch.Uniform, Width = 416, Height = Math.Clamp(_owner.Bounds.Height - 240, 160, 420) },
            CloseButtonText = "关闭"
        }.ShowAsync(_owner);
    });

    static AssetId[] Ids(AssetEntry[] entries) => Array.ConvertAll(entries, e => e.Reference.AssetId);

    internal Task FavoriteAsync(AssetEntry[] entries, bool favorite) => RunAsync("正在更新收藏…",
        token => Library.EditAsync(Ids(entries), new AssetEdit(IsFavorite: favorite), token));

    internal Task RenameAsync(AssetEntry entry) => EditAsync([entry], "重命名", entry.Name, "仅更改素材库中的名称。",
        text => string.IsNullOrWhiteSpace(text) ? throw new IOException("素材名称不能为空。") : new AssetEdit(Name: text));

    internal Task GroupAsync(AssetEntry[] entries) => RunAsync("正在移动素材…", async token => {
        var current = entries[0].GroupId;
        if (entries.Any(entry => entry.GroupId != current))
            current = null;
        var (accepted, target) = await AssetGroupTree.PickAsync(_owner, Library, current);
        if (accepted && entries.Any(entry => entry.GroupId != target))
            await Library.MoveAssetsAsync(Ids(entries), target, token);
    });

    static string[] ParseTags(string text) => text.Split([',', '，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    internal Task<bool> SaveDetailsAsync(AssetId id, string? name, string? tags) => RunAsync("正在更新素材…",
        token => Library.EditAsync([id], new AssetEdit(Name: name, Tags: tags == null ? null : ParseTags(tags)), token));

    internal Task TagsAsync(AssetEntry[] entries) => EditAsync(entries, "编辑标签",
        entries.Length == 1 ? string.Join("，", entries[0].Tags) : "",
        entries.Length == 1 ? "用逗号分隔标签。留空可清除标签。" : $"将替换所选 {entries.Length} 项的全部标签。用逗号分隔，留空可清除标签。",
        text => new AssetEdit(Tags: ParseTags(text)));

    Task EditAsync(AssetEntry[] entries, string title, string value, string hint, Func<string, AssetEdit> edit) =>
        RunAsync("正在更新素材…", async token => {
            var input = new TextBox { Text = value };
            input.SelectAll();
            var result = await new FAContentDialog {
                Title = title, Content = new StackPanel { Spacing = 10, Children = { Description(hint), input } },
                PrimaryButtonText = "保存", CloseButtonText = "取消", DefaultButton = FAContentDialogButton.Primary
            }.ShowAsync(_owner);
            if (result == FAContentDialogResult.Primary)
                await Library.EditAsync(Ids(entries), edit(input.Text?.Trim() ?? ""), token);
        });

    internal Task RemoveAsync(AssetEntry[] entries) => RunAsync("正在检查引用…", async token => {
        var subject = entries.Length == 1 ? $"“{entries[0].Name}”" : $"所选 {entries.Length} 项";
        if (await ConfirmAsync("从素材库移除？", $"将从列表中移除{subject}，不会删除磁盘文件。若有素材仍被引用或无法确认引用状态，将停止移除。", "移除"))
            await Dependencies.RemoveAsync(Ids(entries), token);
    });

    internal Task ManageAsync(ExternalUse[] uses) => RunAsync("正在托管外部素材…", async token => {
        if (!await ConfirmAsync("转为托管素材？", $"将 {uses.Length} 项外部素材复制到库中，并更新相关壁纸中的引用。原文件不会被修改，后续更改也不会同步。", "复制并更新"))
            return;
        await Dependencies.ManageAsync(uses, token);
        Notice = $"已托管 {uses.Length} 项外部素材。";
    });

    async Task<bool> ConfirmAsync(string title, string message, string action) => await new FAContentDialog {
        Title = title, Content = Description(message), PrimaryButtonText = action, CloseButtonText = "取消",
        DefaultButton = FAContentDialogButton.Close
    }.ShowAsync(_owner) == FAContentDialogResult.Primary;
}
