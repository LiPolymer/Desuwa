using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Expressions;

namespace Desuwa.Framework.Scene;

public sealed class SceneDocument {
    public Guid Id { get; internal init; } = Guid.NewGuid();
    public IReadOnlyCollection<string> MissingTypes { get; internal init; } = [];
    internal ConditionalWeakTable<object, JsonObject> Extensions { get; init; } = new();
    public Element Root { get; }

    public ImmutableArray<SceneVariable> Variables { get; private set; }
    internal event Action<Guid>? VariableChanged;

    public SceneDocument(Element root, IEnumerable<SceneVariable>? variables = null) {
        if (root is not IContainer)
            throw new ArgumentException("A scene root must be a container.", nameof(root));
        if (root.Parent is not null || root.IsDocumentRoot)
            throw new InvalidOperationException("The root already belongs to a scene or container.");

        root.IsDocumentRoot = true;
        Root = root;
        Variables = variables == null ? [] : [.. variables];
    }

    internal void SetVariable(SceneVariable variable) {
        for (int i = 0; i < Variables.Length; i++) {
            if (Variables[i].Id != variable.Id)
                continue;
            if (Variables[i] == variable)
                return;
            Variables = Variables.SetItem(i, variable);
            VariableChanged?.Invoke(variable.Id);
            return;
        }
        Variables = Variables.Add(variable);
        VariableChanged?.Invoke(variable.Id);
    }
}
