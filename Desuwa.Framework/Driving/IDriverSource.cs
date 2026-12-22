using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Driving;

public enum DriverSourceScope { Surface, Host }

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
    readonly DriverRegistration _entry;
    internal DriverSourceDescriptor(DriverRegistration entry) => _entry = entry;
    public string Id => _entry.Id;
    public string Label { get; internal set; } = "";
    public string? Icon { get; internal set; }
    public string? Category { get; internal set; }
    public DriverSourceScope Scope { get; internal set; }
    public DriverValueKind OutputKind { get; internal set; }
    public DriverInput Input { get; internal set; }
    public PresentationActivity Activity { get; internal set; }
    public bool LiveOnly { get; internal set; }
    public ImmutableArray<ModelField> Parameters { get; internal set; } = [];
    public ImmutableArray<DriverStackSlot> Stacks { get; internal set; } = [];
    public string? TransparentStack { get; internal set; }
    public Func<Driver, bool>? Bypass { get; internal set; }
    public Func<Driver, DriverSignature>? Resolve { get; internal set; }
    public Func<Driver, string>? Summary { get; internal set; }
    public DriverPreview? Preview { get; internal set; }
    internal Action<Driver, DriverSlot>? Initializer { get; set; }
    internal Func<Driver, DriverContext, IDriverRuntime>? Factory { get; set; }
    public DriverSignature Signature(Driver operation) => Resolve?.Invoke(operation) ?? new(Input, OutputKind);
    public Driver Create(DriverSlot? slot = null) {
        var driver = _entry.Create();
        if (slot != null) Initializer?.Invoke(driver, slot);
        return driver;
    }
    public IDriverRuntime CreateRuntime(Driver driver, DriverContext context) => Factory!(driver, context);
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
    public T Parameter<T>(ModelField<T> field) => ModelField<T>.Unpack(Parameter(field.Id));
    public T Parameter<T>(DriverPart part, ModelField<T> field) => ModelField<T>.Unpack(Parameter(part.Path(field.Id)));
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
