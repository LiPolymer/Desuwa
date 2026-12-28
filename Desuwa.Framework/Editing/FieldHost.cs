using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Editing;

/// <summary>Identity of the editable source, independent of the UI used to edit it.</summary>
public sealed record FieldTarget(IDrivable Model, string? FieldId);

/// <summary>Hosts one editor. Binds against <see cref="IPropertyBinding"/> for single, multi, override, and preview contexts.</summary>
public sealed class FieldHost : Decorator {
    internal bool IsAdvanced { get; }

    static readonly AttachedProperty<FieldTarget?> TargetProperty =
        AvaloniaProperty.RegisterAttached<FieldHost, Control, FieldTarget?>("Target");

    /// <summary>Associate a custom control with a field. A null id identifies a complete owned value or variable.</summary>
    public static void Identify(Control control, IDrivable model, string? fieldId) =>
        control.SetValue(TargetProperty, new FieldTarget(model, fieldId));

    public static FieldTarget? TargetOf(Control control) => control.GetValue(TargetProperty);
    public static void ClearTarget(Control control) => control.ClearValue(TargetProperty);

    public FieldHost(Control editor) {
        editor.HorizontalAlignment = HorizontalAlignment.Stretch;
        Child = editor;
    }

    public FieldHost(IDrivable? model, ModelField field, Control editor, string? label = null, bool stacked = false) {
        IsAdvanced = field.IsAdvanced;
        bool isDirectToggle = editor is ToggleSwitch;
        bool isBool = isDirectToggle || (editor is DriverField df && df.Editor is ToggleSwitch);
        bool isFilePicker = editor is FilePicker || (editor is DriverField dfFile && dfFile.Editor is FilePicker);
        editor.HorizontalAlignment = isDirectToggle ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        var title = new TextBlock {
            Text = label ?? field.Label,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 12
        };
        if (stacked && isBool) {
            Grid.SetColumn(editor, 1);
            Child = new Grid {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 6,
                MinHeight = 30,
                Children = { title, editor }
            };
        } else if (stacked || isFilePicker) {
            Child = new StackPanel { Spacing = 4, Children = { title, editor } };
        } else {
            Grid.SetColumn(editor, 1);
            var grid = new Grid {
                ColumnDefinitions = new ColumnDefinitions("88,*"),
                ColumnSpacing = 8,
                Children = { title, editor }
            };
            if (isBool)
                grid.MinHeight = 30;
            Child = grid;
        }
        if (model != null)
            Identify(this, model, field.Id);
    }

    public static FieldHost Bind<T>(
        IPropertyBinding<T> binding,
        EditorBuildContext context,
        string? label = null,
        bool stacked = false,
        IDrivable? driverTarget = null) =>
        Bind((IPropertyBinding)binding, context, label, stacked, driverTarget);

    public static FieldHost Bind(
        IPropertyBinding binding,
        EditorBuildContext context,
        string? label = null,
        bool stacked = false,
        IDrivable? driverTarget = null) {
        ArgumentNullException.ThrowIfNull(binding);
        var field = binding.Field;
        Control editor = EditorRegistry.Create(binding, context);
        if (driverTarget != null && field.Drivable)
            editor = new DriverField(field.Id, editor);
        var host = new FieldHost(driverTarget, field, editor, label, stacked) {
            IsVisible = binding.IsVisible
        };
        binding.Changed += () => host.IsVisible = binding.IsVisible;
        return host;
    }
}
