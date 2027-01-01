using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;

namespace Desuwa.Framework.Scene;

public sealed partial class SceneDocument : ObservableObject {
    [ObservableProperty] public partial ImmutableList<ParameterDefinition> Parameters { get; set; } = [];
    public Guid Id { get; internal init; } = Guid.NewGuid();
    public IReadOnlyCollection<string> MissingTypes { get; internal init; } = [];
    internal ConditionalWeakTable<object, JsonObject> Extensions { get; init; } = new();
    public Element Root { get; }
    public VariableCollection Variables { get; }
    internal BlockBoard Board {
        get;
        set => SetProperty(ref field, value);
    } = BlockBoard.Empty;

    public SceneDocument(Element root) {
        if (root is not IContainer)
            throw new ArgumentException("A scene root must be a container.", nameof(root));
        if (root.Parent is not null || root.IsDocumentRoot)
            throw new InvalidOperationException("The root already belongs to a scene or container.");

        root.IsDocumentRoot = true;
        Root = root;
        Variables = new VariableCollection(this);
    }
}
