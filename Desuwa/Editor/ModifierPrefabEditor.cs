using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Note;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

// The preview host is private to this editor. Only its stack and parameter definitions leave it.
internal sealed class ModifierPrefabEditor {
    readonly ScopedAssetServices _scope;
    readonly ModifierPrefabDocument _definition;
    readonly SceneDocument _preview;
    readonly PrefabActions? _actions;
    readonly Func<bool>? _current;
    readonly PrefabLibrary? _library;
    PrefabEntryInfo? _revision;
    EditorToolWindow _tools = null!;
    bool _saving;
    bool Creating => _current != null;
    internal Element Host { get; }
    internal string Title => Creating ? "创建修饰器预置" : $"修饰器预置  ›  {_definition.Name}";

    ModifierPrefabEditor(ScopedAssetServices scope, ModifierPrefabDocument definition, Element? host,
        PrefabActions? actions = null, Func<bool>? current = null) {
        _scope = scope;
        _definition = definition;
        _actions = actions;
        _current = current;
        if (!Creating) {
            _revision = scope.Describe(definition.Id);
            _library = scope.OwnerLibraryOf(definition.Id);
            if (_revision is not { IsReadOnly: false, Kind: PrefabKind.Modifier } || _library == null)
                throw new InvalidOperationException("预置不可编辑，请先另存副本。");
        }
        var root = new ContainerElement();
        Host = host == null ? new NoteElement { Title = "Desuwa", Text = "预览修饰器效果" }
            : new CloneContext(scope.GlobalPrefabs.Registry).Clone(host);
        Host.Name = "预览";
        Host.IsEnabled = true;
        Host.IsLocked = false;
        Host.Modifiers.Clear();
        foreach (var member in definition.Modifiers) Host.Modifiers.Add(member);
        root.Children.Add(Host);
        ((FreeArrangement)root.Arrangement).GetPlacement(Host).SetFill(24);
        _preview = new SceneDocument(root) { Parameters = definition.Parameters.ToImmutableList() };
    }

    internal static Task<bool> CreateAsync(Window owner, ScopedAssetServices scope, ModifierPrefabDocument definition,
        Element host, PrefabActions? actions, Func<bool> current) =>
        new ModifierPrefabEditor(scope, definition, host, actions, current).OpenAsync(owner);

    internal static async Task EditAsync(Window owner, ScopedAssetServices scope, Guid id, Element? host = null) {
        try {
            if (scope.Resolve(id) is not ModifierPrefabDocument definition)
                throw new InvalidOperationException("找不到修饰器预置。");
            await new ModifierPrefabEditor(scope, definition, host).OpenAsync(owner);
        } catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or
            UnauthorizedAccessException or ArgumentException or JsonException or NotSupportedException) {
            if (owner.IsVisible)
                await new FAContentDialog { Title = "无法编辑修饰器预置", Content = ex.Message, CloseButtonText = "确定" }.ShowAsync(owner);
        }
    }

    async Task<bool> OpenAsync(Window owner) {
        using var scene = new SceneSession(_preview, _scope.GlobalPrefabs.Registry, ScenePurpose.Editor, _scope);
        using var surface = scene.CreateSurface();
        using var editor = new EditorSession(scene, null, () => _ = SaveAsync(true), modifierEditor: this);
        return await editor.OpenModifier(owner, surface);
    }

    internal void Configure(EditorToolWindow tools, SceneSurface surface) {
        _tools = tools;
        tools.Title = Title;
        tools.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        tools.MinWidth = 610;
        tools.MinHeight = 420;
        tools.Width = 800;
        tools.Height = 590;
        tools.HierarchyPanel.IsVisible = tools.ParametersButton.IsVisible = tools.VariablesButton.IsVisible = tools.AssetsButton.IsVisible = false;
        tools.HierarchyTitle.Text = "效果预览";
        tools.CancelPrefab.IsVisible = tools.ModifierPanel.IsVisible = true;
        tools.CancelPrefab.Click += (_, _) => tools.ReturnFromPrefab(false);
        tools.ModifierPreview.Children.Add(surface);
        tools.DefinitionName.Text = _definition.Name;
        tools.DefinitionName.IsVisible = Creating;
        tools.DefinitionLocation.IsVisible = Creating && _actions?.CanSaveLocal == true;
        tools.DefinitionHint.Text = Creating ? "保存后将所选修饰器替换为关联实例。" : "保存后所有关联实例都会更新，已有覆盖和驱动会保留。";
        tools.SyncHint.IsVisible = true;
        tools.SyncHint.Text = Creating ? "右键属性可公开为参数" : _library == _scope.GlobalPrefabs ? "我的预置库" : "当前壁纸素材集";
        tools.Opened += (_, _) => surface.UpdateLayout();
        if (Creating) {
            tools.FinishPrefab.Content = tools.CollapsedFinishButton.Content = "保存并替换";
            ToolTip.SetTip(tools.FinishPrefab, "保存并替换所选修饰器 (Ctrl+S)");
            tools.SaveButton.IsVisible = tools.CollapsedSaveButton.IsVisible = false;
            tools.DefinitionName.TextChanged += (_, _) => Refresh();
        }
        Refresh();
    }

    internal void Refresh() {
        _tools.DefinitionParameters.Text = $"公开参数  ·  {_preview.Parameters.Count}";
        _tools.FinishPrefab.IsEnabled = _tools.CollapsedFinishButton.IsEnabled = Host.Modifiers.Count > 0 &&
            (!Creating || !string.IsNullOrWhiteSpace(_tools.DefinitionName.Text));
    }

    internal async Task SaveAsync(bool finish) {
        if (_saving || !_tools.IsVisible) return;
        _saving = true;
        _tools.EndInput();
        _tools.DefinitionError.IsVisible = false;
        _tools.IsEnabled = false;
        try {
            var name = Creating ? _tools.DefinitionName.Text?.Trim() : _definition.Name;
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("请输入预置名称。");
            var document = _definition with { Name = name, Modifiers = Host.Modifiers, Parameters = _preview.Parameters };
            if (document.ResolveParameters(_scope.GlobalPrefabs.Registry).Count != document.Parameters.Count)
                throw new InvalidOperationException("有公开参数失去了来源，请在「公开参数」中更换来源或移除。");
            bool local = Creating ? _actions?.CanSaveLocal == true && _tools.DefinitionLocation.SelectedIndex == 1
                : _library != _scope.GlobalPrefabs;
            if (!local)
                document = await ScopedAssetServices.PromotePrivateAssetsToGlobalAsync(document, _scope.Bundle,
                    _scope.GlobalAssets, _scope.GlobalPrefabs, CancellationToken.None);
            if (!_tools.IsVisible) return;
            if (Creating ? !_current!() : _scope.Describe(document.Id) != _revision || _scope.OwnerLibraryOf(document.Id) != _library)
                throw new InvalidOperationException("来源已更改，请取消并重新打开，避免覆盖其他修改。");
            var library = _library ?? (local ? _actions!.EnsureLocalLibrary() : _scope.GlobalPrefabs);
            library.Save(document);
            _revision = _scope.Describe(document.Id);
            _tools.SetSaveStatusOverride("已保存");
            if (finish || Creating) _tools.ReturnFromPrefab(true);
        } catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or
            UnauthorizedAccessException or ArgumentException or JsonException or NotSupportedException) {
            _tools.SetSaveStatusOverride("保存失败");
            _tools.DefinitionError.Text = ex.Message;
            _tools.DefinitionError.IsVisible = true;
        } finally {
            _saving = false;
            _tools.IsEnabled = true;
        }
    }
}
