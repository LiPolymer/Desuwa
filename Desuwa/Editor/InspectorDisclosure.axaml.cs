using Avalonia.Automation;
using Avalonia.Controls;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

internal sealed partial class InspectorDisclosure : Button {
    protected override System.Type StyleKeyOverride => typeof(Button);
    public InspectorDisclosure() => InitializeComponent();

    internal InspectorDisclosure(string title, Control body, Control? icon) : this() {
        Caption.Text = title;
        IconSlot.Child = icon;
        IconSlot.IsVisible = icon != null;
        Click += (_, _) => {
            body.IsVisible = !body.IsVisible;
            Refresh();
        };
        Refresh();

        void Refresh() {
            Chevron.Symbol = body.IsVisible ? FASymbol.ChevronDown : FASymbol.ChevronRight;
            var label = $"{(body.IsVisible ? "折叠" : "展开")}{title}";
            AutomationProperties.SetName(this, label);
            ToolTip.SetTip(this, label);
        }
    }
}
