using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

internal sealed class BlockDriverPanel : Decorator, IDisposable {
    readonly EditorWorkspace _workspace;
    readonly SceneSurface _surface;
    readonly Action _close;
    DriverSlotButton? _source;
    DriverStackPanel? _panel;
    IDrivable? _target;
    DriverSlot? _slot;

    internal BlockDriverPanel(EditorWorkspace workspace, SceneSurface surface, Action close) {
        _workspace = workspace;
        _surface = surface;
        _close = close;
        Width = 395;
    }

    internal void Open(SceneBlock block, DriverSlot slot) {
        var enabled = block.Element?.IsEffectivelyLocked() != true;
        // Mount against the owning property even when opening an operation parameter.
        // This keeps variable cycle checks, runtime samples and stack budgets in scope.
        var model = block.Model;
        var rootSlot = slot;
        if (model is Driver operation) {
            var stack = operation.Parent!;
            while (stack.Owner!.Operation is { } parent) stack = parent.Parent!;
            model = stack.Owner!.Model!;
            var field = model.Drivers.Single(pair => pair.Value == stack).Key;
            rootSlot = SceneBlocks.Project(_surface.Document, _surface.Registry,
                _surface.Services.Get<Desuwa.Framework.Prefabs.IPrefabResolver>()).Values.Single(b => b.Model == model).Inputs.Single(s => s.Id == field);
        }

        var allowHost = model is not SceneVariable variable || _surface.Document.Board.Nodes.Any(node =>
            node.HostId != null && node.Outputs.Contains(variable));
        if (_panel != null && _target == block.Model && _slot == slot &&
            _source!.IsBlockSource(model, rootSlot, allowHost)) {
            _panel.IsEnabled = enabled;
            return;
        }

        Dispose();
        _source = new DriverSlotButton(model, [rootSlot], _surface, _workspace, allowHostSources: allowHost);
        try {
            _source.MountTool(control => {
                _panel = (DriverStackPanel)control;
                _panel.IsEnabled = enabled;
                Child = DriverSlotButton.BlockView(_panel, _close);
            }, rootSlot.Id);
            if (block.Model is Driver driver) _source.FocusParameter(driver, slot);
            _target = block.Model;
            _slot = slot;
        } catch {
            Dispose();
            throw;
        }
    }

    public void Dispose() {
        _source?.Dispose(); // Also unmounts its stack, stops sampling and clears bypass.
        _source = null;
        _panel = null;
        _target = null;
        _slot = null;
        Child = null;
    }
}

internal sealed partial class DriverSlotButton {
    internal bool IsBlockSource(IDrivable model, DriverSlot slot, bool allowHost) =>
        _model == model && _stackSlot == slot && _allowHostSources == allowHost;

    internal static Grid BlockView(DriverStackPanel panel, Action close) {
        var detail = panel.Header.Child!;
        panel.Header.Child = null;
        panel.Header.IsVisible = false;
        var header = Row(detail, ToolIcon(FluentGlyph.Dismiss, close, "关闭驱动器"));
        header.Margin = new Thickness(16, 8, 12, 8);
        Grid.SetRow(panel, 1);
        return new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { header, panel } };
    }

    internal void FocusParameter(Driver operation, DriverSlot slot) {
        var key = slot.Id;
        _focus = new Branch(operation.Id, key);
        SelectOnly(operation.Stack(key).FirstOrDefault()?.Id ?? Guid.Empty);
        RefreshStack();
    }
}
