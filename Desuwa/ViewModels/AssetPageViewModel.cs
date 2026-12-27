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
    internal PrefabLibrary? Prefabs { get; }
    internal AssetDependencyIndex Dependencies { get; }
    internal Window Owner => _owner;
    internal Guid? CurrentGroup { get; set; }
    internal bool IsManagedVisible { get; set; } = true;
    internal event Action? RefreshRequested;
    readonly PluginRegistry _registry;
    readonly Window _owner;
    readonly Action<AssetEntry> _createWallpaper;

    internal AssetPageViewModel(AssetLibrary library, PluginRegistry registry, AssetDependencyIndex dependencies,
        Window owner, Action<AssetEntry> createWallpaper, PrefabLibrary? prefabs = null) {
        Library = library;
        Prefabs = prefabs;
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

    internal void ReportDropError(string message) => Notice = message;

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
        var filters = _registry.FileAssets.Select(k => k.Type.Filter).ToArray();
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
        if (await PickFolderAsync("导入文件夹（按目录层级创建或复用分组）") is { } path)
            await ImportAsync([path], groupId, token);
    });

    internal Task DropAsync(string[] paths) => DropAsync(paths, CurrentGroup);

    internal Task DropAsync(string[] paths, Guid? groupId) =>
        RunAsync("正在准备导入…", token => ImportAsync(paths, groupId, token));

    async Task ImportAsync(string[] paths, Guid? groupId, CancellationToken token) {
        Progress = "正在扫描素材…";
        IProgress<string> progress = new Progress<string>(message => {
            if (_operation?.Token == token)
                Progress = message;
        });
        Notice = await Task.Run(async () => {
            var pending = new Stack<(string Path, Guid? Parent)>();
            for (int i = paths.Length - 1; i >= 0; i--)
                pending.Push((paths[i], groupId));

            int imported = 0, duplicates = 0, unsupported = 0, skipped = 0, failed = 0;
            string? firstError = null;
            var known = Library.Entries.Select(entry => entry.Reference.AssetId).ToHashSet();
            while (pending.TryPop(out var item)) {
                token.ThrowIfCancellationRequested();
                var path = item.Path;
                try {
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) {
                        skipped++;
                        continue;
                    }
                    if ((attributes & FileAttributes.Directory) != 0) {
                        var directory = new DirectoryInfo(path);
                        if (Library.Store.IsManaged(Path.Join(directory.FullName, Path.DirectorySeparatorChar.ToString()))) {
                            skipped++;
                            continue;
                        }
                        progress.Report($"正在扫描 · {directory.Name}");
                        var children = new List<string>();
                        foreach (var child in Directory.EnumerateFileSystemEntries(path)) {
                            token.ThrowIfCancellationRequested();
                            children.Add(child);
                        }
                        var name = directory.Parent == null ? "根目录" : directory.Name;
                        var parent = await Library.EnsureGroupAsync(item.Parent, name, token);
                        // Visit siblings in name order so the first occurrence of a duplicate is predictable.
                        children.Sort(StringComparer.OrdinalIgnoreCase);
                        for (int i = children.Count - 1; i >= 0; i--)
                            pending.Push((children[i], parent));
                        continue;
                    }
                    if (_registry.FileAssets.FirstOrDefault(k => k.Type.Accepts(path)) is not { } kind) {
                        unsupported++;
                        continue;
                    }
                    progress.Report($"正在导入第 {imported + duplicates + failed + 1} 项 · {Path.GetFileName(path)}");
                    var reference = await AssetImport.ImportAsync(Library, path, kind.Type, token, item.Parent);
                    if (known.Add(reference.AssetId))
                        imported++;
                    else
                        duplicates++;
                } catch (Exception ex) when (Expected(ex)) {
                    failed++;
                    firstError ??= $"{path}：{ex.Message}";
                }
            }
            var result = imported + duplicates + failed == 0 ? "未找到支持的素材文件。" : $"已导入 {imported} 个文件。";
            if (duplicates > 0)
                result += $"已有 {duplicates} 个文件，保留原分组。";
            if (unsupported > 0)
                result += $"跳过 {unsupported} 个不支持的文件。";
            if (skipped > 0)
                result += $"跳过 {skipped} 个链接或素材库目录。";
            if (failed > 0)
                result += $"{failed} 项失败。{firstError}";
            return result;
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
        if (failed > 0)
            Notice = $"已{verb} {items.Count - failed} 项，{failed} 项失败。{firstError}";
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
    });

    async Task<bool> ConfirmAsync(string title, string message, string action) => await new FAContentDialog {
        Title = title, Content = Description(message), PrimaryButtonText = action, CloseButtonText = "取消",
        DefaultButton = FAContentDialogButton.Close
    }.ShowAsync(_owner) == FAContentDialogResult.Primary;
}
