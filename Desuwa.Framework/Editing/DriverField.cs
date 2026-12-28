using Avalonia.Controls;

namespace Desuwa.Framework.Editing;

/// <summary>Wrap one inspector control to expose its declared driver slot beside the field.</summary>
public sealed class DriverField : Grid {
    public string Slot { get; set; } = string.Empty;
    public Control Editor => Children[0];

    public DriverField() { }

    public DriverField(string slot, Control field) {
        Slot = slot;
        Children.Add(field);
    }

    public void AttachButton(Control button) {
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        RowDefinitions = new RowDefinitions("Auto,Auto");
        ColumnSpacing = 3;
        SetColumn(button, 1);
        Children.Add(button);
    }

    public void AttachReadout(Control readout) {
        SetRow(readout, 1);
        SetColumnSpan(readout, 2);
        Children.Add(readout);
    }
}
