using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

public partial class ModifierStack {
    bool _prefabBusy;
    FAContentDialog? _activeDialog;

    async Task<FAContentDialogResult> ShowDialogAsync(FAContentDialog dialog) {
        _activeDialog = dialog;
        try {
            return await dialog.ShowAsync(Window.HostWindow);
        } finally {
            _activeDialog = null;
        }
    }

    async Task RunPrefabActionAsync(Func<Task> action) {
        if (Workspace.ModifierTool is { } tool) {
            tool.Activate();
            return;
        }
        if (_disposed || _prefabBusy || Scoped == null) return;
        _prefabBusy = true;
        try {
            Window.EndInput();
            if (!_disposed) await action();
        } catch (Exception ex) when (ex is InvalidOperationException or JsonException or IOException or InvalidDataException
            or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            if (!_disposed && Window.HostWindow.IsVisible)
                await ShowDialogAsync(new FAContentDialog { Title = "修饰器预置操作失败", Content = ex.Message, CloseButtonText = "确定" });
        } finally {
            _prefabBusy = false;
        }
    }

    internal Task CopyAndSwitchAsync(PrefabModifier instance) => RunPrefabActionAsync(async () => {
        var id = instance.PrefabId;
        if (await PrefabActions.CopyPluginPrefabAsync(Scoped!, id, Window.HostWindow, switchInstance: true, show: ShowDialogAsync) is { } copy &&
            !_disposed && instance.Owner == Element && instance.PrefabId == id)
            Workspace.EditStructure(() => instance.PrefabId = copy);
    });

    internal Task ApplyDefaultsAsync(PrefabModifier instance) => RunPrefabActionAsync(async () => {
        var scoped = Scoped!;
        var id = instance.PrefabId;
        if (scoped.Describe(id) is not { IsReadOnly: false, Kind: PrefabKind.Modifier } info ||
            scoped.OwnerLibraryOf(id) is not { } library)
            throw new InvalidOperationException("找不到可编辑的修饰器预置。");
        var dialog = new FAContentDialog {
            Title = $"更新「{info.Name}」的默认值？",
            Content = "将当前覆盖写入预置，所有引用它的实例都会收到新默认值。保留当前实例的覆盖和驱动。预置库更改无法通过场景撤销。",
            PrimaryButtonText = "更新预置", CloseButtonText = "取消"
        };
        if (await ShowDialogAsync(dialog) != FAContentDialogResult.Primary || _disposed ||
            instance.Owner != Element || instance.PrefabId != id) return;
        if (scoped.OwnerLibraryOf(id) != library || scoped.Describe(id) != info ||
            scoped.Resolve(id) is not ModifierPrefabDocument document)
            throw new InvalidOperationException("预置已更改，请检查后重试。");
        ModifierPrefabs.ApplyDefaults(document, instance, Registry);
        if (library == scoped.GlobalPrefabs)
            await scoped.SaveModifierPrefab(document);
        else
            library.Save(document);
    });

    internal Task UnpackAsync(PrefabModifier instance) => RunPrefabActionAsync(() => {
        int index = Element.Modifiers.IndexOf(instance);
        if (index >= 0) {
            GuardPublishedParameters([instance]);
            var (members, variables) = ModifierPrefabs.Unpack(instance, Registry, Scoped!, Surface.Document);
            Replace(index, 1, members, variables);
        }
        return Task.CompletedTask;
    });

    void Replace(int start, int count, IReadOnlyList<Modifier> replacements, IReadOnlyList<SceneVariable>? variables = null) {
        Workspace.EditStructure(() => {
            if (variables != null)
                foreach (var variable in variables) Surface.Document.Variables.Add(variable);
            var stack = Element.Modifiers;
            for (int i = start + count - 1; i >= start; i--) stack.RemoveAt(i);
            for (int i = 0; i < replacements.Count; i++) stack.Insert(start + i, replacements[i]);
        });
        if (!_disposed) Reveal(start);
    }

    // Include hidden fields and owned/driver descendants, not only the current picker candidates.
    void GuardPublishedParameters(IReadOnlyList<Modifier> members) {
        var parameters = Surface.Document.Parameters;
        if (parameters.Count == 0) return;
        var roots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in members) {
            roots.Add($"modifier:{member.Id:D}");
            ContentGraph.WalkSubtree(member, Registry, node => {
                if (node.Model is Driver driver) roots.Add($"driver:{driver.Id:D}");
            });
        }
        foreach (var parameter in parameters) {
            int slash = parameter.Target.IndexOf('/');
            if (roots.Contains(slash < 0 ? parameter.Target : parameter.Target[..slash]))
                throw new InvalidOperationException($"场景公开参数「{parameter.Name}」指向所选修饰器，请先重新指定来源或取消公开。");
        }
    }

    internal Task EditPrefabAsync(PrefabModifier instance) => RunPrefabActionAsync(() =>
        ModifierPrefabEditor.EditAsync(Window.HostWindow, Scoped!, instance.PrefabId, Workspace, instance));

    internal Task SavePrefabAsync(Modifier[] members) => RunPrefabActionAsync(async () => {
        GuardPublishedParameters(members);
        var name = Registry.ModifierName(members[0]);
        var document = ModifierPrefabs.Extract(name, members, [], Registry, Surface.Document);
        bool changed = false;
        using var observer = new SceneObserver(Surface.Document, () => changed = true);
        observer.Arm();
        var source = Element;
        bool Current() => !changed && members[0].Owner == source && Window.HostWindow.IsVisible;
        if (!await ModifierPrefabEditor.CreateAsync(Window.HostWindow, Scoped!, document, Workspace, members, Actions, Current))
            return;
        if (!Current())
            throw new InvalidOperationException("已保存预置，但场景在保存期间发生了变化，未替换原修饰器。");
        if (!_disposed) SelectMode.IsChecked = false;
        Replace(source.Modifiers.IndexOf(members[0]), members.Length, [new PrefabModifier { PrefabId = document.Id }]);
    });

    void OnPrefabDrop(object? sender, DragEventArgs e) {
        e.DragEffects = DragDropEffects.None;
        if (!CanLink || _disposed || _prefabBusy || PrefabDrag.Read(e.DataTransfer) is not { } data ||
            Scoped!.Describe(data.PrefabId)?.Kind != PrefabKind.Modifier) return;
        e.Handled = true;
        var link = new PrefabModifier { PrefabId = data.PrefabId };
        if (Issue(link, adding: true) != null) return;
        e.DragEffects = DragDropEffects.Copy;
        if (e.RoutedEvent != DragDrop.DropEvent) return;
        int index = 0;
        var y = e.GetPosition(Cards).Y;
        while (index < Cards.Children.Count && y > Cards.Children[index].Bounds.Center.Y) index++;
        SelectMode.IsChecked = false;
        Insert(link, index);
    }
}
