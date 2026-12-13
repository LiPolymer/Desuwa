using System.Collections.Generic;
using Avalonia.Controls;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.Editor;

public partial class InspectorHeader : UserControl {
    public InspectorHeader() => InitializeComponent();

    internal void ShowElement(Element element, PluginRegistry registry) {
        DataContext = element;
        var path = new Stack<string>();
        path.Push(registry[element.GetType()].Id);
        for (var parent = element.Parent as Element; parent != null; parent = parent.Parent as Element)
            path.Push(string.IsNullOrWhiteSpace(parent.Name) ? registry[parent.GetType()].Id : parent.Name);
        PathLabel.Text = string.Join("  ›  ", path);
    }
}
