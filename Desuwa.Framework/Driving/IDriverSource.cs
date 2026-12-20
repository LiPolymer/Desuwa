using Avalonia;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Driving;

public enum DriverSourceScope {
    Surface,
    Host
}

[Flags]
public enum DriverSourceParams {
    None = 0,
    Period = 1,
    Phase = 2,
    Smoothing = 4,
    Variable = 8
}

public sealed record DriverSourceDescriptor(
    string Id,
    string Label,
    DriverSourceScope Scope,
    DriverSourceParams Parameters,
    DriverValueKind OutputKind,
    PresentationActivity Activity,
    bool LiveOnly = false);

public readonly record struct DriverSampleContext(
    object Owner,
    int DriverIndex,
    bool IsHovered,
    Point? NormalizedPointer);

public interface IDriverSourceFactory {
    DriverSourceDescriptor Descriptor { get; }
    IDriverSourceInstance Create(SceneSurface surface);
}

public interface IDriverSourceInstance : IDisposable {
    /// <summary>
    /// Raised when an external source transitions from idle back to active (e.g. audio resumes).
    /// Contract: invoke on the UI thread.
    /// </summary>
    event Action? Woke { add { } remove { } }

    void SetActive(bool active) { }
    void PrepareFrame(TimeSpan elapsed, double dtSeconds) { }
    DriverValue Sample(ValueDriver driver, in DriverSampleContext context, out bool needsMore);
}

internal sealed class DelegateDriverSourceFactory(
    DriverSourceDescriptor descriptor,
    Func<SceneSurface, IDriverSourceInstance> factory) : IDriverSourceFactory {
    public DriverSourceDescriptor Descriptor { get; } = descriptor;
    public IDriverSourceInstance Create(SceneSurface surface) => factory(surface);
}
