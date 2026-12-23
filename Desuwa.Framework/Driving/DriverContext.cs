using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Driving;

public sealed class DriverContext : IRuntimeContext {
    readonly CancellationTokenSource _lifetime = new();
    bool _cancelled;

    internal SceneSurface Surface { get; }
    public IServiceProvider Services => Surface.Session.Services;
    public CancellationToken Lifetime { get; }
    public SceneClock Clock => Surface.Session.Clock;
    public ScenePurpose Purpose => Surface.Session.Purpose;
    public bool IsPaused => Surface.IsPaused;
    public string? DisplayName => Surface.DisplayName;

    internal DriverContext(SceneSurface surface) {
        Surface = surface;
        Lifetime = _lifetime.Token;
    }

    internal void Cancel() {
        if (_cancelled)
            return;
        _cancelled = true;
        _lifetime.Cancel();
    }

    internal void Dispose() => _lifetime.Dispose();
}
