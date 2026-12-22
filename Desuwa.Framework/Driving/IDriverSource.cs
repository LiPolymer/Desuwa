using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Driving;

public enum DriverSourceScope { Surface, Host }
public sealed record DriverChoice(string Id, string Label);

public sealed record DriverParameter(string Id, string Label, DriverValue Default,
    double Min = -DriverMath.MaxAmount, double Max = DriverMath.MaxAmount, double Step = .1,
    ImmutableArray<DriverChoice> Choices = default, Func<Driver, bool>? Visible = null,
    Func<Driver, bool>? UseSlotUnits = null, double DisplayScale = 1, bool Drivable = false) {
    public bool ShowInInspector { get; init; } = true;
    internal Func<IDrivable, DriverValue> Getter { get; init; } = null!;
    internal Action<IDrivable, DriverValue>? Setter { get; init; }
    public DriverValue Read(IDrivable model) => Getter(model);
    public void Write(IDrivable model, DriverValue value) {
        if (!Accepts(value)) throw new ArgumentOutOfRangeException(nameof(value));
        (Setter ?? throw new InvalidOperationException($"No editor for '{Id}'."))(model, value);
    }
    internal static void ValidateKey(string key) {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key.Contains('/') || key.StartsWith('$')) throw new ArgumentException($"Invalid driver key '{key}'.");
    }
    internal void Validate() {
        ValidateKey(Id);
        if (!Accepts(Default) || !double.IsFinite(Min) || !double.IsFinite(Max) ||
            !double.IsFinite(Step) || Step <= 0 || !double.IsFinite(DisplayScale) || DisplayScale <= 0 ||
            Choices.Any(c => string.IsNullOrWhiteSpace(c.Id)) || Choices.DistinctBy(c => c.Id).Count() != Choices.Length)
            throw new ArgumentException($"Invalid driver field '{Id}'.");
    }
    public ImmutableArray<DriverChoice> Choices { get; init; } = Choices.IsDefault ? [] : Choices;
    public bool Accepts(DriverValue value) {
        if (value.Kind != Default.Kind) return false;
        if (value.Kind == DriverValueKind.Vector2) {
            var v = value.AsVector();
            return DriverMath.IsFiniteInRange(v.X, Min, Max) && DriverMath.IsFiniteInRange(v.Y, Min, Max);
        }
        if (Choices.Length == 0)
            return value.Kind != DriverValueKind.Number || DriverMath.IsFiniteInRange(value.AsNumber(), Min, Max);
        foreach (var choice in Choices)
            if (value.Kind == DriverValueKind.String && value.AsString() == choice.Id) return true;
        return false;
    }
}

public sealed record DriverStackSlot(string Id, string Label, DriverValueKind InputKind, DriverValueKind OutputKind,
    int? MaxCount = null, bool AllowRangeWrapping = false,
    Func<Driver, bool>? CanUnwrap = null, bool AlwaysEvaluate = false) {
    internal Func<Driver, DriverStack> Get { get; init; } = null!;
}

public readonly record struct DriverInput {
    public bool ReadsInput { get; }
    public DriverValueKind? Kind { get; }
    DriverInput(DriverValueKind? kind) => (ReadsInput, Kind) = (true, kind);
    public static DriverInput None => default;
    public static DriverInput Any => new(null);
    public static implicit operator DriverInput(DriverValueKind kind) => new(kind);
    public bool Accepts(DriverValueKind kind) => Kind == null || Kind == kind;
}

public readonly record struct DriverSignature(DriverInput Input, DriverValueKind Output);

/// <summary>Draw a non-interactive, clipped row preview. Samples are existing outputs, oldest first.</summary>
public delegate void DriverPreview(DrawingContext drawing, Rect bounds, IPen pen, Driver operation,
    ReadOnlySpan<DriverValue> samples);

/// <summary>Input and OutputKind describe a newly inserted operation. Resolve is evaluated on configuration changes.</summary>
public sealed class DriverSourceDescriptor {
    readonly PluginRegistration _entry;
    internal DriverSourceDescriptor(PluginRegistration entry) => _entry = entry;
    public string Id => _entry.Id;
    public string Label { get; internal set; } = "";
    public string? Icon { get; internal set; }
    public string? Category { get; internal set; }
    public DriverSourceScope Scope { get; internal set; }
    public DriverValueKind OutputKind { get; internal set; }
    public DriverInput Input { get; internal set; }
    public PresentationActivity Activity { get; internal set; }
    public bool LiveOnly { get; internal set; }
    public ImmutableArray<DriverParameter> Parameters { get; internal set; } = [];
    public ImmutableArray<DriverStackSlot> Stacks { get; internal set; } = [];
    public string? TransparentStack { get; internal set; }
    public Func<Driver, bool>? Bypass { get; internal set; }
    public Func<Driver, DriverSignature>? Resolve { get; internal set; }
    public Func<Driver, string>? Summary { get; internal set; }
    public DriverPreview? Preview { get; internal set; }
    internal Action<Driver, DriverSlot>? Initializer { get; set; }
    internal Func<Driver, SceneSurface, IDriverRuntime>? Factory { get; set; }
    public DriverSignature Signature(Driver operation) => Resolve?.Invoke(operation) ?? new(Input, OutputKind);
    public Driver Create(DriverSlot? slot = null) {
        var driver = _entry.Create<Driver>();
        if (slot != null) Initializer?.Invoke(driver, slot);
        return driver;
    }
    public IDriverRuntime CreateRuntime(Driver driver, SceneSurface surface) => Factory!(driver, surface);
}

internal interface IDriverInvocation {
    DriverValue Parameter(string id);
    DriverValue EvaluateStack(string id, DriverValue input);
    string? Issue { get; set; }
}

/// <summary>Valid only for this sample. Child stacks are lazy, and inherit this frame's timing and host.</summary>
public readonly ref struct DriverSampleContext {
    readonly IDriverInvocation _invocation;
    public object Owner { get; }
    public Driver Operation { get; }
    readonly DriverValue? _input;
    public bool HasInput => _input.HasValue;
    public DriverValue Input => _input ?? throw new InvalidOperationException("This operation declares no input.");
    public DriverValue? Previous { get; }
    public double DeltaSeconds { get; }
    public bool IsHovered { get; }
    public Point? NormalizedPointer { get; }

    internal DriverSampleContext(IDriverInvocation invocation, object owner, Driver operation, DriverValue? input,
        DriverValue? previous, double dt, bool hovered, Point? pointer) {
        _invocation = invocation;
        Owner = owner;
        Operation = operation;
        _input = input;
        Previous = previous;
        DeltaSeconds = dt;
        IsHovered = hovered;
        NormalizedPointer = pointer;
    }

    public DriverValue Parameter(string id) => _invocation.Parameter(id);
    public DriverValue Parameter(DriverParameter p) => Parameter(p.Id);
    public DriverValue EvaluateStack(string id, DriverValue input) => _invocation.EvaluateStack(id, input);
    public void Warn(string issue) => _invocation.Issue = issue;
}

/// <summary>One instance per active operation on a surface. Pausing suspends it; leaving the branch disposes it.</summary>
public interface IDriverRuntime : IDisposable {
    event Action? Woke { add { } remove { } }
    void SetActive(bool active) { }
    void PrepareFrame(TimeSpan elapsed, double dtSeconds) { }
    DriverValue Sample(in DriverSampleContext context, out bool needsMore);
}
