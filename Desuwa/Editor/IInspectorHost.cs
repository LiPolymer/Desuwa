using System;
using Avalonia.Controls;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Ponder;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

/// <summary>Minimal window surface required by <see cref="InspectorSession"/> and <see cref="ModifierStack"/> so both the main editor and <see cref="Ponder.PonderWindow"/> share the exact same inspector UI.</summary>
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
