using Desuwa.Models;

namespace Desuwa.Services;

public enum PresentationLayer {
    Wallpaper
}

public readonly record struct DisplaySlot(string MonitorPersistentId, PresentationLayer Layer) {
    public static DisplaySlot Wallpaper(string monitorPersistentId) =>
        new(monitorPersistentId, PresentationLayer.Wallpaper);
}

public sealed record DisplayInfo(
    string PersistentId,
    nint MonitorId,
    int Number,
    string Name,
    int Width,
    int Height,
    double Scale,
    bool IsPrimary,
    string? AssignedSceneId,
    string StatusText,
    string? ErrorNotice,
    bool IsPaused,
    bool CanEdit,
    double RefreshRateHz = 60,
    int? TargetFpsOverride = null,
    int EffectiveTargetFps = FrameRateLimits.Default,
    int X = 0,
    int Y = 0);

public sealed record SceneSaveIssue(string SceneId, string Message);
