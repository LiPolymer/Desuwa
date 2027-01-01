using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using FluentAvalonia.UI.Controls;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton {
    InspectorSection? _customSection;
    Driver? _customDriver;
    readonly List<(DriverField Field, Button Button)> _inlineButtons = [];

    void ClearInlineButtons() {
        foreach (var (field, button) in _inlineButtons) field.Children.Remove(button);
        _inlineButtons.Clear();
    }

    void UnmountInspector() {
        ClearInlineButtons();
        var section = _customSection;
        _customSection = null;
        _customDriver = null;
        section?.Dispose();
    }

    void RenderParameters(DriverStackPanel window, DriverSlot slot, Driver driver) {
        var panel = window.Inspector.Children;
        if (_surface.Registry[driver.SourceId].GetInspector(false) is not { } registration) {
            if (driver.GetFields().Count != 0) panel.Add(Parameters(slot, driver));
            return;
        }

        // Keep the mounted view (and keyboard focus) across edits to its live model.
        if (_customSection == null) {
            var host = new Border();
            _customSection = new InspectorSection(_workspace, _section?.Selection ?? [], registration, [driver], null, host) {
                ParameterVariables = _section?.ParameterVariables
            };
            _customDriver = driver;
            host.Child = _customSection.View;
            panel.Add(host);
        }
        ClearInlineButtons();
        var fields = driver.GetFields().Where(p => p.Drivable && p.Visible?.Invoke(driver) != false).ToList();
        if (fields.Count == 0) return;
        Visit(_customSection.View!);

        void Visit(ILogical node) {
            if (node is DriverField field) {
                var index = fields.FindIndex(p => p.Id == field.Slot);
                if (index < 0) return;
                if (_section?.ParameterVariables == null && FieldHost.TargetOf(field) == null)
                    FieldHost.Identify(field, driver, field.Slot);
                var button = BindingButton(driver, fields[index]);
                field.AttachButton(button);
                _inlineButtons.Add((field, button));
                fields.RemoveAt(index);
                return;
            }
            foreach (var child in node.LogicalChildren) {
                Visit(child);
                if (fields.Count == 0) break;
            }
        }
    }

    Control Parameters(DriverSlot slot, Driver driver, ModelField? only = null) {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(2, 0, 2, 2) };
        var source = Descriptor(driver)!;
        var branch = _locations[driver.Id].Parent;
        List<(Func<IDrivable, bool> Predicate, bool Visible)>? conditions = null;
        foreach (var p in driver.GetFields()) {
            if (only != null && p.Id != only.Id) continue;
            if (p.Visible is { } visible) {
                var shown = visible(driver);
                (conditions ??= []).Add((visible, shown));
                if (!shown) continue;
            }
            if (!p.ShowInInspector) {
                if (p.Drivable) panel.Children.Add(BindingRow(driver, p));
                continue;
            }
            var valueObj = p.ReadObject(driver);
            bool structural = p.Hints.Choice != null || p.SignalKind == DriverValueKind.Bool;
            void SetObject(object? v) {
                if (_disposed || !_locations.TryGetValue(driver.Id, out var loc) || loc.Operation != driver ||
                    p.Type.EqualsBoxed(v, p.ReadObject(driver)) || !p.AcceptsObject(v)) return;
                var version = _model.Drivers.StructureVersion;
                _editingParameter = !structural;
                try { p.WriteObject(driver, v); }
                finally { _editingParameter = false; }
                if (structural) return;
                // Numeric and text edits keep focus unless they actually change the inspector layout.
                if (conditions != null)
                    foreach (var (predicate, shown) in conditions)
                        if (predicate(driver) != shown) {
                            Refresh();
                            return;
                        }
                if (version != _model.Drivers.StructureVersion) Refresh();
                else UpdateRowSummary(driver);
            }

            var native = p.SignalKind is DriverValueKind.Number or DriverValueKind.Vector2 &&
                slot.Kind == source.Signature(driver).Output && p.UseSlotUnits?.Invoke(driver) == true;
            for (var path = branch; native && path.Key != null; path = _locations[path.Owner].Parent)
                if (ParamOf(path) is { } operand && operand.UseSlotUnits?.Invoke(At(path.Owner)) != true)
                    native = false;
            var label = native && slot.Unit != "" ? $"{p.Label} ({slot.Unit})" : p.Label;
            var binding = p.CreatePreviewBinding(valueObj, SetObject);
            Control editor = FieldEditor.Create(binding, new EditorBuildContext(_surface.Services, native ? slot : p.Slot));
            if (p.Drivable && only == null) editor = Row(editor, BindingButton(driver, p));
            panel.Children.Add(new FieldHost(driver, p, editor, label));
        }
        return panel;
    }

    Control BindingRow(Driver driver, ModelField parameter) =>
        new FieldHost(driver, parameter, BindingButton(driver, parameter));

    FAMenuFlyout ParameterMenu(Driver driver, ModelField parameter) {
        var item = new FAMenuFlyoutItem { Text = "公开参数或定位" };
        item.Click += (_, _) => _workspace.ShowParameters(driver, parameter.Id);
        return new FAMenuFlyout { Items = { item } };
    }

    Button BindingButton(Driver driver, ModelField parameter) {
        var address = new Branch(driver.Id, parameter.Id);
        var stack = driver.Stack(parameter.Id);
        var bound = stack.Count != 0;
        var missing = bound && stack.Any(Missing);
        var drive = new Button {
            Content = MakeIcon(missing ? FluentGlyph.Warning : bound ? FluentGlyph.Layer : FluentGlyph.MathFormula, 14),
            Width = 28, Height = 32, MinWidth = 0, MinHeight = 0
        };
        drive.Classes.Add("driverSlot");
        if (!Embedded && _section?.ParameterVariables == null) drive.ContextFlyout = ParameterMenu(driver, parameter);
        drive.Classes.Set("active", bound && !missing);
        drive.Classes.Set("missing", missing);
        drive.IsEnabled = bound || Nesting(address) < DriverTree.MaxDepth;
        var tip = bound ? $"编辑{parameter.Label}驱动" : $"驱动{parameter.Label}";
        ToolTip.SetTip(drive, tip);
        Avalonia.Automation.AutomationProperties.SetName(drive, tip);
        drive.Click += (_, _) => {
            if (_stack == null || !_locations.ContainsKey(driver.Id)) return;
            Reveal(address);
            if (bound) SelectBranch(address);
            else ShowStackPicker(address);
        };
        ListenForBranchDrop(drive, address);
        return drive;
    }
}
