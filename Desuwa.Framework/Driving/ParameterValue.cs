using System.Text.Json;
using System.Text.Json.Nodes;

namespace Desuwa.Framework.Driving;

public enum ParameterValueKind {
    Signal,
    Property
}

/// <summary>
/// Immutable parameter/override value separating hot-path <see cref="DriverValue"/> signals
/// from structured JSON property or owned-model snapshots.
/// </summary>
public readonly record struct ParameterValue {
    static readonly JsonSerializerOptions CompactOptions = new() { MaxDepth = 256 };
    static readonly JsonDocumentOptions ParseOptions = new() { MaxDepth = 256 };

    readonly DriverValue _signal;
    readonly string? _json;

    public ParameterValueKind Kind { get; }
    public bool IsSignal => Kind == ParameterValueKind.Signal;
    public bool IsProperty => Kind == ParameterValueKind.Property;

    ParameterValue(DriverValue signal) {
        Kind = ParameterValueKind.Signal;
        _signal = signal;
        _json = null;
    }

    ParameterValue(string canonicalJson) {
        Kind = ParameterValueKind.Property;
        _signal = default;
        _json = canonicalJson;
    }

    public DriverValue Signal => IsSignal
        ? _signal
        : throw new InvalidOperationException("Parameter value is a structured property, not a signal.");

    public bool TryGetSignal(out DriverValue value) {
        if (IsSignal) {
            value = _signal;
            return true;
        }
        value = default;
        return false;
    }

    public static ParameterValue FromSignal(DriverValue value) => new(value);

    public static ParameterValue FromJson(JsonNode? node) =>
        new(node == null ? "null" : node.ToJsonString(CompactOptions));

    public JsonNode? ReadJson() {
        if (!IsProperty)
            throw new InvalidOperationException("Parameter value is a signal, not a structured property.");
        if (_json == null || _json == "null")
            return null;
        return JsonNode.Parse(_json, documentOptions: ParseOptions);
    }

    public JsonObject ReadJsonObject() =>
        ReadJson() as JsonObject ?? throw new JsonException("Expected a JSON object property snapshot.");

    public ParameterValue Clamp(double min, double max) =>
        IsSignal ? FromSignal(_signal.Clamp(min, max)) : this;

    public static implicit operator ParameterValue(DriverValue value) => FromSignal(value);

    public override string ToString() => IsSignal ? _signal.ToString() : (_json ?? "null");
}
