using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Expressions;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Plugins;

public sealed class PluginBuilder {
    readonly string _pluginId;
    readonly List<PluginRegistration> _registrations = [];
    readonly Dictionary<Type, Func<object>> _services = [];
    internal List<ExpressionInput> ExpressionInputs { get; } = [];
    internal List<ExpressionFunction> ExpressionFunctions { get; } = [];

    internal PluginBuilder(string pluginId) {
        ValidateId(pluginId);
        _pluginId = pluginId;
    }

    internal bool Published { get; set; }

    internal IReadOnlyList<PluginRegistration> Registrations => _registrations;

    internal IReadOnlyDictionary<Type, Func<object>> Services => _services;

    internal Action<int, JsonObject>? SceneMigration { get; private set; }

    /// <summary>Upgrade this plugin's records in a legacy scene root before model construction.
    /// Receives the original schema version. Leave unrelated records and extension fields intact.</summary>
    public void MigrateScene(Action<int, JsonObject> upgrade) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(upgrade);
        if (SceneMigration != null)
            throw new InvalidOperationException($"Plugin '{_pluginId}' already registered a scene migration.");
        SceneMigration = upgrade;
    }

    public ElementBuilder<T> Element<T>(string id) where T : Element, new() => new(Add<T>(id));
    public ArrangementBuilder<T> Arrangement<T>(string id) where T : Arrangement, new() => new(Add<T>(id));
    public ModifierBuilder<T> Modifier<T>(string id) where T : Modifier, new() => new(Add<T>(id));

    public ModifierBuilder<T> PropertyModifier<T>(string id) where T : PropertyModifier, new() =>
        Modifier<T>(id).State(
            static (model, state) => PropertyState.Write(model.Properties, state),
            static (model, state) => PropertyState.Read(model.Properties, state));

    public void Service<T>(Func<T> factory) where T : class {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(factory);
        if (!_services.TryAdd(typeof(T), factory))
            throw new InvalidOperationException($"Service '{typeof(T)}' is already registered.");
    }

    /// <summary>Declare an input; publish its samples on the owning SceneExpressions session.</summary>
    public void ExpressionInput(string id, string name, ExpressionLiteral initial) {
        EnsureMutable();
        ValidateId(id);
        ExpressionInputs.Add(new(new($"{_pluginId}:{id}", name, initial.Type, default), initial));
    }

    /// <summary>Register a pure function. Return null for an invalid argument value.</summary>
    public void ExpressionFunction(string id, string name, ExpressionType result, ImmutableArray<ExpressionType> parameters,
        Func<IReadOnlyList<ExpressionLiteral>, ExpressionLiteral?> function) {
        EnsureMutable();
        ValidateId(id);
        ExpressionFunctions.Add(new(new($"{_pluginId}:{id}", name, result, parameters.IsDefault ? [] : parameters), (args, _) => function(args)));
    }

    PluginRegistration Add<T>(string id) where T : class, new() {
        EnsureMutable();
        ValidateId(id);
        var entry = new PluginRegistration($"{_pluginId}:{id}", typeof(T), static () => new T());
        _registrations.Add(entry);
        return entry;
    }

    void EnsureMutable() {
        if (Published)
            throw new InvalidOperationException($"Plugin '{_pluginId}' is already registered.");
    }

    static void ValidateId(string id) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (id.Contains(':') || id.Any(char.IsWhiteSpace))
            throw new ArgumentException("Plugin and local IDs cannot contain whitespace or ':'.", nameof(id));
    }
}
