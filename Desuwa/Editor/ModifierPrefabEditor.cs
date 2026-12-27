using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Desuwa.Framework.Modifiers;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Note;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

// History, variables and parameters belong to the draft, not the scene displaying it.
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
    readonly EditorWorkspace? _parent;
    readonly Modifier[] _originals;
    internal string Title => Creating ? "创建修饰器预置" : $"修饰器预置  ›  {_definition.Name}";

    ModifierPrefabEditor(ScopedAssetServices scope, ModifierPrefabDocument definition, EditorWorkspace? parent, Modifier[] originals,
        PrefabActions? actions = null, Func<bool>? current = null) {
        _scope = scope;
        _parent = parent;
        _originals = originals;
        var host = originals.FirstOrDefault()?.Owner;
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
        Host = host == null ? new NoteElement() : scope.GlobalPrefabs.Registry[host].Create();
        Host.Name = definition.Name;
        Host.IsEnabled = true;
        Host.IsLocked = false;
        Host.Modifiers.Clear();
        foreach (var member in definition.Modifiers) Host.Modifiers.Add(member);
        root.Children.Add(Host);
        _preview = new SceneDocument(root) { Parameters = definition.Parameters.ToImmutableList() };
        foreach (var variable in definition.Variables) _preview.Variables.Add(variable);
    }

    internal static Task<bool> CreateAsync(Window owner, ScopedAssetServices scope, ModifierPrefabDocument definition,
        EditorWorkspace parent, Modifier[] members, PrefabActions? actions, Func<bool> current) =>
        new ModifierPrefabEditor(scope, definition, parent, members, actions, current).OpenAsync(owner);

    internal static async Task EditAsync(Window owner, ScopedAssetServices scope, Guid id,
        EditorWorkspace? parent = null, PrefabModifier? instance = null) {
        try {
            if (scope.Resolve(id) is not ModifierPrefabDocument definition)
                throw new InvalidOperationException("找不到修饰器预置。");
            parent ??= (owner as EditorAssetsWindow)?.Workspace;
            if (parent != null && instance == null) {
                instance = parent.ActiveLayer.SelectedHosts.Concat(parent.ActiveLayer.Surface.Hosts)
                    .SelectMany(h => h.Context.Element.Modifiers).OfType<PrefabModifier>().FirstOrDefault(m => m.PrefabId == id);
            }
            await new ModifierPrefabEditor(scope, definition, parent, instance == null ? [] : [instance]).OpenAsync(owner);
        } catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or
            UnauthorizedAccessException or ArgumentException or JsonException or NotSupportedException) {
            if (owner.IsVisible)
                await new FAContentDialog { Title = "无法编辑修饰器预置", Content = ex.Message, CloseButtonText = "确定" }.ShowAsync(owner);
        }
    }

    async Task<bool> OpenAsync(Window owner) {
        if (_parent?.ModifierTool is { } existing) {
            existing.Activate();
            return false;
        }
        if (owner is EditorAssetsWindow { Owner: EditorToolWindow main }) owner = main;
        using var scene = new SceneSession(_preview, _scope.GlobalPrefabs.Registry, ScenePurpose.Editor, _scope);
        using var editor = new EditorSession(scene, null, () => _ = SaveAsync(true), modifierEditor: this);
        return await editor.OpenModifier(owner, _parent, _originals);
    }

    internal void Configure(EditorToolWindow tools) {
        _tools = tools;
        tools.Title = Title;
        tools.UseModifierLayout();
        tools.CancelPrefab.Click += (_, _) => tools.ReturnFromPrefab(false);
        tools.DefinitionSettings.IsVisible = Creating;
        tools.DefinitionName.Text = _definition.Name;
        tools.DefinitionLocation.IsVisible = Creating && _actions?.CanSaveLocal == true;
        tools.SyncHint.IsVisible = true;
        tools.SyncHint.Text = Creating ? "右键属性可公开为参数" : _library == _scope.GlobalPrefabs ? "我的预置库" : "当前壁纸素材集";
        if (Creating) {
            tools.FinishPrefab.Content = tools.CollapsedFinishButton.Content = "保存并替换";
            ToolTip.SetTip(tools.FinishPrefab, "保存并替换所选修饰器 (Ctrl+S)");
            tools.SaveButton.IsVisible = tools.CollapsedSaveButton.IsVisible = false;
            tools.DefinitionName.TextChanged += (_, _) => Refresh();
        }
        Refresh();
    }

    internal void Refresh() {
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
            var document = _definition with {
                Name = name, Modifiers = Host.Modifiers, Variables = _preview.Variables, Parameters = _preview.Parameters
            };
            var resolved = document.ResolveParameters(_scope.GlobalPrefabs.Registry).Select(p => p.Definition).ToHashSet();
            if (document.Parameters.Any(p => !resolved.Contains(p)))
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
