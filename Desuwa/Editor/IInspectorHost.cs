using System;
using Avalonia.Controls;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Ponder;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

/// <summary>Shared inspector surface for the desktop editor and the scene workbench.</summary>
internal interface IInspectorHost {
    Window HostWindow { get; }
    FANavigationView InspectorNav { get; }
    FANavigationViewItem PlacementTab { get; }
    FANavigationViewItemSeparator PlacementSeparator { get; }
    FANavigationViewItem ComponentTab { get; }
    FANavigationViewItem LayoutTab { get; }
    FANavigationViewItem ModifiersTab { get; }
    FANavigationViewItem DeveloperTab { get; }
    Border InspectorHeaderHost { get; }
    ScrollViewer SectionScroll { get; }
    Grid Sections { get; }
    void SetInspectorCount(int count);
    void EndInput();
    void OpenPonder(PonderDefinition definition, PluginRegistry registry, IServiceProvider services);
}
