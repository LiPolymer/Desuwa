using Desuwa.Framework.Expressions;

namespace Desuwa.Framework.Properties;

// Fields belong to the document, not to an inspector or a particular display.
public sealed class PropertySet(Action<string> changed) {
    internal const string DayTracks = "dayProgress";
    internal const string Expressions = "expressions";
    readonly Dictionary<string, PropertyField> _fields = [];

    public IReadOnlyCollection<PropertyField> Fields => _fields.Values;
    public bool HasBindings => _fields.Values.Any(static f => f is NumberProperty { IsBound: true });
    internal bool HasDayTracks => _fields.Values.Any(static f => f is NumberProperty n && !n.Keys.IsEmpty);
    internal IEnumerable<ExpressionNode> Bindings => _fields.Values.OfType<NumberProperty>()
        .Select(n => n.Expression).OfType<ExpressionNode>();

    public NumberProperty Number(string key, string label, double minimum, double maximum, double initial,
        string unit = "", double step = 1, bool slider = false) =>
        Add(new NumberProperty(key, label, minimum, maximum, initial, unit, step, slider, 1, changed));

    public NumberProperty Percent(string key, string label, double initial, bool slider = false) =>
        Add(new NumberProperty(key, label, 0, 1, initial, "%", 0.01, slider, 100, changed));

    public ToggleProperty Toggle(string key, string label, bool initial = false) =>
        Add(new ToggleProperty(key, label, initial, changed));

    T Add<T>(T field) where T : PropertyField {
        if (field.Key is DayTracks or Expressions)
            throw new ArgumentException($"'{DayTracks}' is reserved for tracks.");
        _fields.Add(field.Key, field);
        return field;
    }

    public void Reset() {
        foreach (var field in _fields.Values)
            field.Reset();
    }
}

public abstract class PropertyField {
    private protected PropertyField(string key, string label, Action<string> changed) {
        Key = key;
        Label = label;
        Changed = changed;
    }

    public string Key { get; }
    public string Label { get; }
    private protected Action<string> Changed { get; }
    public abstract void Reset();
}

public sealed class ToggleProperty : PropertyField {
    readonly bool _initial;
    bool _value;

    internal ToggleProperty(string key, string label, bool initial, Action<string> changed) : base(key, label, changed) =>
        _initial = _value = initial;

    public bool Value {
        get => _value;
        set {
            if (value == _value)
                return;
            _value = value;
            Changed(Key);
        }
    }

    public override void Reset() => Value = _initial;
}
