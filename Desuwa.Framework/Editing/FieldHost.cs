using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Editing;

/// <summary>Identity of the editable source, independent of the UI used to edit it.</summary>
public sealed record FieldTarget(IDrivable Model, string? FieldId);

/// <summary>Hosts one editor. Detached values intentionally have no source in the author document.</summary>
public sealed class FieldHost : Decorator {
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

    public FieldHost(IDrivable model, ModelField field, Control editor, string? label = null, bool stacked = false) {
        editor.HorizontalAlignment = HorizontalAlignment.Stretch;
        var title = new TextBlock {
            Text = label ?? field.Label, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12
        };
        if (stacked) Child = new StackPanel { Spacing = 4, Children = { title, editor } };
        else {
            Grid.SetColumn(editor, 1);
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("88,*"), ColumnSpacing = 8, Children = { title, editor } };
        }
        Identify(this, model, field.Id);
    }

    internal static FieldHost Bind(IDrivable model, ModelField field, IServiceProvider services,
        string? label, bool stacked, out Action update) {
        var current = field.Read(model);
        bool refreshing = false;
        Action<DriverValue> refresh = null!;
        Control editor = FieldEditor.Create(field, current, Write, field.Slot, out refresh, services);
        if (field.Drivable) editor = new DriverField(field.Id, editor);
        var host = new FieldHost(model, field, editor, label, stacked) { IsVisible = field.Visible?.Invoke(model) != false };
        update = () => {
            if (field.Visible != null) host.IsVisible = field.Visible(model);
            Sync(field.Read(model));
        };
        return host;

        void Sync(DriverValue value) {
            if (current == value && value.Kind != DriverValueKind.Color) return;
            refreshing = true;
            try { refresh(current = value); }
            finally { refreshing = false; }
        }
        void Write(DriverValue value, bool structural) {
            if (refreshing || value == current) return;
            if (!field.Accepts(value)) return;
            // Synchronous notifications see the value already displayed. Also handle silent setter coercion.
            current = value;
            field.Write(model, value);
            var actual = field.Read(model);
            if (actual != current) Sync(actual);
        }
    }
}
