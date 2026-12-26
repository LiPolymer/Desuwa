using Avalonia.Automation;
using Avalonia.Controls;
using FluentIcons.Common;

namespace Desuwa.Editor;

internal sealed partial class InspectorDisclosure : Button {
    protected override System.Type StyleKeyOverride => typeof(Button);
    public InspectorDisclosure() => InitializeComponent();
    internal void Expand() => OnClick();
    internal void SetTitle(string title) {
        Caption.Text = title;
        RefreshLabel();
    }

    internal void MarkPrefab() {
        CaptionHost.Child = null;
        CaptionHost.Child = PrefabMark.After(Caption);
    }

    internal void SetIcon(Control? icon) {
        IconSlot.Child = icon;
        IconSlot.IsVisible = icon != null;
    }

    void RefreshLabel() {
        var label = $"{(Chevron.Icon == Icon.ChevronDown ? "折叠" : "展开")}{Caption.Text}";
        AutomationProperties.SetName(this, label);
        ToolTip.SetTip(this, label);
    }

    internal InspectorDisclosure(string title, Control body, Control? icon) : this() {
        SetIcon(icon);
        Click += (_, _) => {
            body.IsVisible = !body.IsVisible;
            Chevron.Icon = body.IsVisible ? Icon.ChevronDown : Icon.ChevronRight;
            RefreshLabel();
        };
        Chevron.Icon = body.IsVisible ? Icon.ChevronDown : Icon.ChevronRight;
        SetTitle(title);
    }
}
