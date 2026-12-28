using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Plugins;

/// <summary>
/// Built-in framework plugin providing the prefab/template system and lossless missing-content compatibility layer.
/// </summary>
internal sealed class DesuwaFrameworkPlugin : IPlugin {
    public const string PluginId = "desuwa.framework";
    public const string PrefabElementLocalId = "prefab-element";
    public const string PrefabModifierLocalId = "prefab-modifier";
    public const string PrefabElementTypeId = $"{PluginId}:{PrefabElementLocalId}";
    public const string PrefabModifierTypeId = $"{PluginId}:{PrefabModifierLocalId}";

    public string Id => PluginId;

    public void Register(PluginBuilder builder) {
        // Prefab & template system
        builder.Modifier<PrefabModifier>(PrefabModifierLocalId)
            .State(PrefabInstanceState.Write, PrefabInstanceState.Read);
        builder.Element<PrefabElement>(PrefabElementLocalId)
            .State(PrefabInstanceState.Write, PrefabInstanceState.Read)
            .View(static (_, _) => new PrefabElementView())
            .Preview();

        // Missing-content recovery placeholders (render-only; their internal IDs never enter saved documents)
        builder.Element<MissingElement>("missing-element")
            .View(static (item, _) => MissingContentView.Label(item));
        builder.Element<MissingContainer>("missing-container")
            .View(static (item, _) => MissingContentView.Container(item));
        builder.Modifier<MissingModifier>("missing-modifier");
        builder.Arrangement<MissingArrangement>("missing-arrangement")
            .Presenter(static _ => MissingContentView.CreatePresenter());
    }
}
