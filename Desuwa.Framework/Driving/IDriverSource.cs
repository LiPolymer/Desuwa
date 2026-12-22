using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Driving;

public enum DriverSourceScope { Surface, Host }
public sealed record DriverChoice(string Id, string Label);

public sealed record DriverParameter(string Id, string Label, DriverValue Default,
    double Min = -DriverMath.MaxAmount, double Max = DriverMath.MaxAmount, double Step = .1,
    ImmutableArray<DriverChoice> Choices = default, Func<ValueDriver, bool>? Visible = null,
    Func<ValueDriver, bool>? UseSlotUnits = null, double DisplayScale = 1, bool Drivable = false) {
    public string StackId { get; } = "$" + Id;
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
    Func<ValueDriver, bool>? CanUnwrap = null, bool AlwaysEvaluate = false);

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
public delegate void DriverPreview(DrawingContext drawing, Rect bounds, IPen pen, ValueDriver operation,
    ReadOnlySpan<DriverValue> samples);

/// <summary>Input and OutputKind describe a newly inserted operation. Resolve is evaluated on configuration changes.</summary>
public sealed record DriverSourceDescriptor(
    string Id, string Label, DriverSourceScope Scope, DriverValueKind OutputKind,
    PresentationActivity Activity, bool LiveOnly = false, DriverInput Input = default,
    ImmutableArray<DriverParameter> Parameters = default, string? Icon = null,
    ImmutableArray<DriverStackSlot> Stacks = default, Func<ValueDriver, bool>? Bypass = null,
    Func<DriverSlot, ValueDriver, ValueDriver>? Initialize = null,
    string? Category = null, string? TransparentStack = null, Func<ValueDriver, DriverSignature>? Resolve = null,
    Func<ValueDriver, string>? Summary = null, DriverPreview? Preview = null) {
    public DriverSignature Signature(ValueDriver operation) => Resolve?.Invoke(operation) ?? new(Input, OutputKind);
    public ImmutableArray<DriverParameter> Parameters { get; init; } = Parameters.IsDefault ? [] : Parameters;
    public ImmutableArray<DriverStackSlot> Stacks { get; init; } = Stacks.IsDefault ? [] : Stacks;
}

internal interface IDriverInvocation {
    DriverValue Parameter(DriverParameter p);
    DriverValue EvaluateStack(string id, DriverValue input);
    string? Issue { get; set; }
}

/// <summary>Valid only for this sample. Child stacks are lazy, and inherit this frame's timing and host.</summary>
public readonly ref struct DriverSampleContext {
    readonly IDriverInvocation _invocation;
    public object Owner { get; }
    public ValueDriver Operation { get; }
    readonly DriverValue? _input;
    public bool HasInput => _input.HasValue;
    public DriverValue Input => _input ?? throw new InvalidOperationException("This operation declares no input.");
    public DriverValue? Previous { get; }
    public double DeltaSeconds { get; }
    public bool IsHovered { get; }
    public Point? NormalizedPointer { get; }

    internal DriverSampleContext(IDriverInvocation invocation, object owner, ValueDriver operation, DriverValue? input,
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

    public DriverValue Parameter(DriverParameter p) => _invocation.Parameter(p);
    public DriverValue EvaluateStack(string id, DriverValue input) => _invocation.EvaluateStack(id, input);
    public void Warn(string issue) => _invocation.Issue = issue;
}

public interface IDriverSourceFactory {
    DriverSourceDescriptor Descriptor { get; }
    IDriverRuntime Create(SceneSurface surface);
}

/// <summary>Shared per surface. Per-operation state follows the operation ID, not stack position.</summary>
public interface IDriverRuntime : IDisposable {
    event Action? Woke { add { } remove { } }
    void SetActive(bool active) { }
    void PrepareFrame(TimeSpan elapsed, double dtSeconds) { }
    DriverValue Sample(in DriverSampleContext context, out bool needsMore);
}

internal sealed class DelegateDriverSourceFactory(
    DriverSourceDescriptor descriptor,
    Func<SceneSurface, IDriverRuntime> factory) : IDriverSourceFactory {
    public DriverSourceDescriptor Descriptor { get; } = descriptor;
    public IDriverRuntime Create(SceneSurface surface) => factory(surface);
}
