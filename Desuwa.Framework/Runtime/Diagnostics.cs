namespace Desuwa.Framework.Runtime;

public readonly record struct DiagnosticsMetric(string Label, string Value);

public sealed record DiagnosticsContribution(
    string Title,
    string? HeaderSummary,
    IReadOnlyList<DiagnosticsMetric> Metrics,
    IReadOnlyList<string> Details,
    IReadOnlyDictionary<SceneSurface, string>? SurfaceSummaries = null);

public interface IDiagnosticsProbe : IDisposable {
    /// <summary>Called on the UI thread per sampling interval. elapsedSeconds is 0 on the initial priming sample.</summary>
    DiagnosticsContribution? Sample(IReadOnlyList<SceneSurface> surfaces, double elapsedSeconds);
}
