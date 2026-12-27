using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Scene;

namespace Desuwa.Editor;

internal static class VariableDrag {
    sealed record Link(SceneDocument Document, SceneVariable Variable);
    static readonly DataFormat<Link> Format = DataFormat.CreateInProcessFormat<Link>("Desuwa.Variable");
    internal static event Action<SceneDocument, SceneVariable?>? Changed;

    internal static async Task StartAsync(PointerPressedEventArgs press, SceneDocument document, SceneVariable variable) {
        var item = new DataTransferItem();
        item.Set(Format, new Link(document, variable));
        var data = new DataTransfer();
        data.Add(item);
        try {
            Changed?.Invoke(document, variable);
            await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Copy);
        } finally {
            Changed?.Invoke(document, null);
        }
    }

    internal static SceneVariable? Read(IDataTransfer data, IReadOnlyList<SceneVariable> variables) =>
        data.Contains(Format) && data.TryGetValue(Format) is { } link && link.Document.Variables == variables &&
        variables.Contains(link.Variable) ? link.Variable : null;
}

internal sealed partial class DriverSlotButton {
    Control? _field;
    bool _highlight;

    internal void AttachField(Control field) {
        if (_field != null) {
            _field.PointerEntered -= OnFieldHover;
            _field.PointerExited -= OnFieldHover;
            _field.ContextRequested -= OnFieldContext;
            StopListening(_field);
        }
        _field = field;
        field.PointerEntered += OnFieldHover;
        field.PointerExited += OnFieldHover;
        field.ContextRequested += OnFieldContext;
        // Listen for Vector2-to-Vector2 drops on the whole VectorField while
        // still rejecting scalar drops on whole Vector2 fields in OnVariableDrag.
        ListenForDrop(field);
    }

    void OnFieldHover(object? sender, PointerEventArgs e) => UpdateAppearance();

    void ListenForDrop(Control control) {
        DragDrop.SetAllowDrop(control, true);
        control.AddHandler(DragDrop.DragEnterEvent, OnVariableDrag, RoutingStrategies.Bubble, handledEventsToo: true);
        control.AddHandler(DragDrop.DragOverEvent, OnVariableDrag, RoutingStrategies.Bubble, handledEventsToo: true);
        control.AddHandler(DragDrop.DropEvent, OnVariableDrag, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    void StopListening(Control control) {
        control.RemoveHandler(DragDrop.DragEnterEvent, OnVariableDrag);
        control.RemoveHandler(DragDrop.DragOverEvent, OnVariableDrag);
        control.RemoveHandler(DragDrop.DropEvent, OnVariableDrag);
        control.ClearValue(DragDrop.AllowDropProperty);
    }

    void OnDragChanged(SceneDocument document, SceneVariable? variable) {
        if (document.Variables != _variables)
            return;
        _highlight = variable != null && _slots.Any(s => Compatible(s, variable));
        UpdateAppearance();
    }

    void ListenForBranchDrop(Control control, Branch branch, Control? highlightTarget = null) =>
        ListenForTargetDrop(control, () => branch, highlightTarget ?? control);

    void ListenForViewportDrop(Control control, Border frame) =>
        ListenForTargetDrop(control, () => _focus, frame);

    void ListenForTargetDrop(Control control, Func<Branch> resolveBranch, Control highlightTarget) {
        DragDrop.SetAllowDrop(control, true);
        void ClearHighlight() {
            highlightTarget.Classes.Remove("varDropValid");
            highlightTarget.Classes.Remove("varDropInvalid");
            highlightTarget.Classes.Remove("dropTarget");
        }
        void Handle(object? sender, DragEventArgs e) {
            if (_stackSlot is not { } slot || VariableDrag.Read(e.DataTransfer, _variables) is not { } variable) return;
            var branch = resolveBranch();
            e.Handled = true;
            var target = EndKind(slot, branch);
            int count = target == variable.Kind ? 1 : 2;
            bool allowed = Compatible(target, variable) &&
                (target != DriverValueKind.Resource || CanConnect(ParamOf(branch)?.Slot?.Constraint ?? slot.Constraint, variable.Value.Constraint)) &&
                Nesting(branch) < DriverTree.MaxDepth &&
                Room(branch, Layers(branch).Count + count) && NodeCount + count <= DriverTree.MaxNodes;
            e.DragEffects &= allowed ? DragDropEffects.Copy : DragDropEffects.None;
            if (e.RoutedEvent == DragDrop.DropEvent) {
                ClearHighlight();
                if (e.DragEffects != DragDropEffects.None)
                    BindVariable(slot, variable, false, branch);
                return;
            }
            if (highlightTarget is Button) {
                highlightTarget.Classes.Set("dropTarget", allowed);
            } else {
                highlightTarget.Classes.Set("varDropValid", allowed);
                highlightTarget.Classes.Set("varDropInvalid", !allowed);
            }
        }
        void Leave(object? sender, DragEventArgs e) => ClearHighlight();
        control.AddHandler(DragDrop.DragEnterEvent, Handle);
        control.AddHandler(DragDrop.DragOverEvent, Handle);
        control.AddHandler(DragDrop.DragLeaveEvent, Leave);
        control.AddHandler(DragDrop.DropEvent, Handle);
    }

    void OnVariableDrag(object? sender, DragEventArgs e) {
        if (_disposed || VariableDrag.Read(e.DataTransfer, _variables) is not { } variable)
            return;
        if (ReferenceEquals(sender, _field) && _slots.Count == 1 &&
            _slots[0].Kind == DriverValueKind.Vector2 && variable.Kind != DriverValueKind.Vector2) {
            e.DragEffects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        e.Handled = true;
        var compatible = _slots.Where(s => Compatible(s, variable)).ToList();
        e.DragEffects &= compatible.Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        if (e.RoutedEvent != DragDrop.DropEvent || e.DragEffects == DragDropEffects.None)
            return;
        if (compatible.Count == 1) {
            var slot = compatible[0];
            if (!HasLayers(slot) && !Converters(variable.Kind, slot.Kind).Skip(1).Any()) {
                BindVariable(slot, variable, replace: false);
                return;
            }
        }
        // Leave the native drag loop before transferring focus to a popup.
        Dispatcher.UIThread.Post(() => {
            if (_disposed || !_variables.Contains(variable))
                return;
            _drop = variable;
            ShowHome();
            _flyout.ShowAt(this);
        });
    }
}
