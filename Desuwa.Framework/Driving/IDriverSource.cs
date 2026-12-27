using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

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
    public Assets.ResourceConstraint? TargetConstraint { get; }
    public double DeltaSeconds { get; }
    public bool IsHovered { get; }
    public Point? NormalizedPointer { get; }

    internal DriverSampleContext(IDriverInvocation invocation, object owner, Driver operation, DriverValue? input,
        DriverValue? previous, double dt, bool hovered, Point? pointer, Assets.ResourceConstraint? targetConstraint) {
        TargetConstraint = targetConstraint;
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
    public T Parameter<T>(ModelField<T> field) {
        var value = Parameter(field.Id);
        return typeof(T) == typeof(double) || typeof(T) == typeof(Vector) || typeof(T) == typeof(bool) ||
               typeof(T) == typeof(Color) || typeof(T) == typeof(string) || typeof(T) == typeof(int) ||
               typeof(T) == typeof(Point)
            ? ModelField<T>.Unpack(value)
            : field.FromSignal(value);
    }
    public T Parameter<T>(DriverPart part, ModelField<T> field) {
        var value = Parameter(part.Path(field.Id));
        return typeof(T) == typeof(double) || typeof(T) == typeof(Vector) || typeof(T) == typeof(bool) ||
               typeof(T) == typeof(Color) || typeof(T) == typeof(string) || typeof(T) == typeof(int) ||
               typeof(T) == typeof(Point)
            ? ModelField<T>.Unpack(value)
            : field.FromSignal(value);
    }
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
