using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

/// <summary>
/// Editor actions for creating, promoting, and unpacking Element Prefabs.
/// </summary>
internal sealed class PrefabActions {
    readonly SceneSession _session;
    readonly EditorWorkspace _workspace;
    readonly ScopedAssetServices? _scoped;
    readonly string? _sceneId;
    readonly SceneBundleManager? _bundles;
    readonly Action<Guid, Guid?>? _openPrefabEditor;

    internal PrefabActions(
        SceneSession session,
        EditorWorkspace workspace,
        string? sceneId,
        SceneBundleManager? bundles,
        Action<Guid, Guid?>? openPrefabEditor) {
        _session = session;
        _workspace = workspace;
        _scoped = session.Services.Get<ScopedAssetServices>();
        _sceneId = sceneId;
        _bundles = bundles;
        _openPrefabEditor = openPrefabEditor;
    }

    internal bool CanEditPrefabs => _openPrefabEditor != null && _scoped != null;

    internal bool CanSaveLocal => !string.IsNullOrEmpty(_sceneId) && _bundles != null;

    internal PrefabLibrary EnsureLocalLibrary() {
        var bundle = _bundles!.EnsureBundle(_sceneId!);
        _scoped!.AttachBundle(bundle);
        return bundle.Prefabs;
    }

    internal bool CanSaveAsPrefab(IReadOnlyList<Element> selection) =>
        selection.Count == 1 &&
        selection[0] is IContainer &&
        selection[0].Parent != null &&
        _scoped != null;

    internal bool CanEditPrefab(IReadOnlyList<Element> selection) =>
        CanEditPrefabs &&
        selection.Count == 1 &&
        selection[0] is PrefabElement pe &&
        pe.PrefabId != Guid.Empty &&
        _scoped!.Describe(pe.PrefabId) is { IsReadOnly: false, Kind: PrefabKind.Element };

    internal bool CanUnpack(IReadOnlyList<Element> selection) =>
        selection.Count == 1 &&
        selection[0] is PrefabElement pe &&
        pe.Parent != null &&
        pe.PrefabId != Guid.Empty &&
        _scoped?.Describe(pe.PrefabId)?.Kind == PrefabKind.Element;

    internal bool CanCopyAndSwitch(IReadOnlyList<Element> selection) =>
        selection is [PrefabElement { Parent: not null } pe] && _scoped?.Describe(pe.PrefabId)?.Source == PrefabSource.Plugin;

    internal bool CanPromoteToGlobal(IReadOnlyList<Element> selection) =>
        selection.Count == 1 &&
        selection[0] is PrefabElement pe &&
        pe.PrefabId != Guid.Empty &&
        _scoped?.Describe(pe.PrefabId)?.Source == PrefabSource.SceneBundle;

    internal void EditPrefab(PrefabElement element) {
        if (CanEditPrefab([element]))
            _openPrefabEditor!(element.PrefabId, element.Id);
    }

    internal void EditPrefabById(Guid prefabId) {
        if (CanEditPrefabs && _scoped!.Describe(prefabId) is { IsReadOnly: false, Kind: PrefabKind.Element })
            _openPrefabEditor!(prefabId, null);
    }

    internal async Task CopyAndSwitchAsync(PrefabElement element, Window owner) {
        if (_scoped == null || element.Parent is not { } parent)
            return;
        var sourceId = element.PrefabId;
        if (await CopyPluginPrefabAsync(_scoped, sourceId, owner, switchInstance: true) is { } copyId &&
            element.Parent == parent && element.PrefabId == sourceId)
            _workspace.EditStructure(() => element.PrefabId = copyId, [element]);
    }

    internal static async Task<Guid?> CopyPluginPrefabAsync(ScopedAssetServices scoped, Guid id, Window owner,
        bool switchInstance = false, Func<FAContentDialog, Task<FAContentDialogResult>>? show = null) {
        if (scoped.Describe(id) is not { Source: PrefabSource.Plugin } info)
            return null;
        var input = new TextBox { Text = $"{info.Name} 副本", MaxLength = 128 };
        var dialog = new FAContentDialog {
            Title = "另存到我的预置库",
            Content = new StackPanel {
                Spacing = 10,
                Children = {
                    new TextBlock {
                        TextWrapping = TextWrapping.Wrap,
                        Text = switchInstance ? "仅当前实例改用可编辑副本，保留参数覆盖和驱动。" : "创建可编辑副本，已有实例仍引用插件预置。"
                    },
                    input
                }
            },
            PrimaryButtonText = switchInstance ? "另存并切换" : "另存副本",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Primary
        };
        input.TextChanging += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        var result = show != null ? await show(dialog) : await dialog.ShowAsync(owner);
        if (result != FAContentDialogResult.Primary || string.IsNullOrWhiteSpace(input.Text))
            return null;
        try {
            return scoped.SavePluginCopy(id, input.Text);
        } catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Text.Json.JsonException or System.IO.InvalidDataException) {
            await new FAContentDialog { Title = "另存预置失败", Content = ex.Message, CloseButtonText = "确定" }.ShowAsync(owner);
            return null;
        }
    }

    internal async Task SaveAsPrefabAsync(Element sourceElement, Window owner) {
        if (_scoped == null || sourceElement is not IContainer container || sourceElement.Parent is not { } parent)
            return;

        var defaultName = string.IsNullOrWhiteSpace(sourceElement.Name) ? "新预置" : sourceElement.Name.Trim();
        var nameBox = new TextBox { Text = defaultName, PlaceholderText = "输入预置名称", MaxLength = 128 };
        var globalRadio = new RadioButton { Content = "保存到我的全局预置库（可跨壁纸复用）", GroupName = "PrefabTarget", IsChecked = false };
        var localRadio = new RadioButton { Content = "仅保存到当前壁纸素材集", GroupName = "PrefabTarget", IsChecked = false, IsEnabled = CanSaveLocal };

        var dialog = new FAContentDialog {
            Title = "保存为预置",
            PrimaryButtonText = "保存并替换",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false
        };

        void UpdatePrimary() =>
            dialog.IsPrimaryButtonEnabled =
                !string.IsNullOrWhiteSpace(nameBox.Text) &&
                (globalRadio.IsChecked == true || localRadio.IsChecked == true);

        nameBox.TextChanging += (_, _) => UpdatePrimary();
        globalRadio.IsCheckedChanged += (_, _) => UpdatePrimary();
        localRadio.IsCheckedChanged += (_, _) => UpdatePrimary();

        dialog.Content = new StackPanel {
            Spacing = 10,
            MinWidth = 340,
            Children = {
                new TextBlock { Text = "预置名称" },
                nameBox,
                new TextBlock { Text = "保存位置（必选）", Margin = new Avalonia.Thickness(0, 4, 0, 0) },
                globalRadio,
                localRadio,
                new TextBlock {
                    Text = "引用的变量、信号及其依赖将复制到预置内。保存后原容器将替换为预置实例。",
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };

        if (await dialog.ShowAsync(owner) != FAContentDialogResult.Primary)
            return;

        bool saveGlobal = globalRadio.IsChecked == true;
        var prefabName = nameBox.Text!.Trim();

        try {
            var serializer = new PrefabSerializer(_session.Registry);
            var extracted = serializer.ExtractContainerDocument(_session.Document, container);
            var prefabId = Guid.NewGuid();
            var prefabDoc = new ElementPrefabDocument(prefabId, prefabName, extracted);
            var instance = new PrefabElement {
                Name = prefabName,
                PrefabId = prefabId,
                IsEnabled = sourceElement.IsEnabled,
                IsLocked = sourceElement.IsLocked
            };
            var document = _session.Document;
            var originalBoard = document.Board;
            var updatedBoard = BlockSelection.ForReplacement(document, sourceElement, instance, _session.Registry);

            if (saveGlobal) {
                prefabDoc = await ScopedAssetServices.PromotePrivateAssetsToGlobalAsync(
                    prefabDoc, _scoped.Bundle, _scoped.GlobalAssets, _scoped.GlobalPrefabs, CancellationToken.None);
                // Also promote any nested scene-bundle prefabs referenced inside this newly created prefab.
                await ScopedAssetServices.PromoteNestedPrefabsToGlobalAsync(
                    prefabDoc, _scoped.Bundle, _scoped.GlobalAssets, _scoped.GlobalPrefabs, CancellationToken.None);
                _scoped.GlobalPrefabs.Save(prefabDoc);
            } else {
                EnsureLocalLibrary().Save(prefabDoc);
            }

            if (_session.Document != document || sourceElement.Parent != parent || document.Board != originalBoard)
                throw new InvalidOperationException("预置已保存，但场景已改变，未替换原容器。");
            _workspace.EditStructure(() => {
                document.Board = updatedBoard;
                SceneSerializer.ReplaceElement(parent, sourceElement, instance);
            }, [instance]);
        } catch (Exception ex) {
            await new FAContentDialog {
                Title = "保存预置失败",
                Content = ex.Message,
                CloseButtonText = "确定"
            }.ShowAsync(owner);
        }
    }

    internal async Task<bool> PromoteToGlobalAsync(IPrefabInstance element, Window owner) {
        if (_scoped == null || _scoped.Bundle == null)
            return false;
        try {
            await ScopedAssetServices.PromotePrefabClosureToGlobalAsync(
                element.PrefabId, _scoped.Bundle, _scoped.GlobalAssets, _scoped.GlobalPrefabs, CancellationToken.None);
            return true;
        } catch (Exception ex) {
            await new FAContentDialog {
                Title = "保存到全局预置库失败",
                Content = ex.Message,
                CloseButtonText = "确定"
            }.ShowAsync(owner);
            return false;
        }
    }

    internal async Task UnpackAsync(PrefabElement element, Window owner) {
        if (_scoped == null || element.Parent is not { } parent)
            return;
        if (_scoped.Resolve(element.PrefabId) is not ElementPrefabDocument prefab)
            return;

        var serializer = new PrefabSerializer(_session.Registry);
        Element unpacked;
        List<SceneVariable> addedVars;
        BlockBoard board;
        try {
            (unpacked, addedVars, board) = serializer.PrepareUnpack(prefab, element.Overrides, _session.Document, element.Drivers);
            var remaining = BlockSelection.ForReplacement(_session.Document, element, unpacked, _session.Registry);
            if (remaining.Layout.ContainsKey(new(unpacked.Id)))
                board = board with { Layout = board.Layout.Remove(new(unpacked.Id)) };
            board = CloneContext.MergeBoard(remaining, board);
        } catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException) {
            await new FAContentDialog {
                Title = "无法解包预置",
                Content = ex.Message,
                CloseButtonText = "确定"
            }.ShowAsync(owner);
            return;
        }
        unpacked.Name = string.IsNullOrWhiteSpace(element.Name) ? prefab.Name : element.Name;
        unpacked.IsEnabled = element.IsEnabled;
        unpacked.IsLocked = element.IsLocked;

        _workspace.EditStructure(() => {
            foreach (var variable in addedVars)
                _session.Document.Variables.Add(variable);
            _session.Document.Board = board;
            SceneSerializer.ReplaceElement(parent, element, unpacked);
        }, [unpacked]);
    }
}
