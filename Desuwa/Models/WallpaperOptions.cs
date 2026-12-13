using System.Collections.Generic;
using Desuwa.Framework.Runtime;

namespace Desuwa.Models;

public enum WallpaperPausePolicy {
    Never,
    Fullscreen,
    Maximized
}

public static class FrameRateLimits {
    public const int Fps30 = 30;
    public const int Fps60 = 60;
    public const int Fps120 = 120;
    public const int Fps165 = 165;
    public const int Fps240 = 240;
    public const int Unlimited = 0;
    public const int VSync = -1;
    public const int Default = Fps60;

    public static IReadOnlyList<int> Presets { get; } = [
        Fps30,
        Fps60,
        Fps120,
        Fps165,
        Fps240,
        Unlimited,
        VSync
    ];

    public static bool IsValid(int value) => value is Fps30 or Fps60 or Fps120 or Fps165 or Fps240 or Unlimited or VSync;

    public static int Normalize(int value) => IsValid(value) ? value : Default;

    public static FrameRateMode GetMode(int value) => Normalize(value) switch {
        Unlimited => FrameRateMode.Unlimited,
        VSync => FrameRateMode.VSync,
        _ => FrameRateMode.Fixed
    };

    public static int GetFixedFps(int value) => Normalize(value) switch {
        Unlimited or VSync => Default,
        var fps => fps
    };
}
