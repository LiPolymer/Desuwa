using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Text.Json;
using Desuwa.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace Desuwa.Services;

public sealed class AppSettings {
    const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunValueName = "Desuwa";

    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal ExperienceSettings Experience => field ??= new(this);
    public bool PowerMode { get; set; }
    public bool DevMode { get; set; }
    public int ThemeIndex { get; set; }
    public bool InterfaceAnimations { get; set; } = true;
    public bool UseMica { get; set; } = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    public DesktopMode DesktopMode { get; set; } = DesktopMode.Wallpaper;
    public WallpaperPausePolicy PausePolicy { get; set; } = WallpaperPausePolicy.Fullscreen;
    public int TargetFps { get; set; } = FrameRateLimits.Default;
    public bool AutoEnableWallpaper { get; set; }
    // Random, install-scoped and anonymous. Lets crash reports be counted per install without identifying anyone.
    public string? InstallId { get; set; }
    // Version of the telemetry notice the user has acknowledged. Bump Telemetry.NoticeVersion to ask again.
    public int TelemetryNoticeVersion { get; set; }
    public string? ActiveSceneId { get; set; }
    public Dictionary<string, string> WallpaperAssignments { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> DisplayTargetFps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> DisabledPlugins { get; set; } = new(StringComparer.Ordinal);

    public static string DefaultDirectory => Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA")
        ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Desuwa");

    public static string DefaultPath => Path.Combine(DefaultDirectory, "settings.json");
    public static string PluginsDirectory => Path.Combine(DefaultDirectory, "plugins");
    public static string PluginDataDirectory => Path.Combine(DefaultDirectory, "plugin-data");

    public static AppSettings Load(string? path = null) {
        var target = Path.GetFullPath(path ?? DefaultPath);
        try {
            if (File.Exists(target)) {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllBytes(target), JsonOptions);
                if (loaded is not null) {
                    loaded.Normalize();
                    return loaded;
                }
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            // Fall back to defaults if settings file is unreadable or corrupt.
            AppLogging.CreateLogger<AppSettings>().LogWarning(ex, "Failed to load settings from '{Path}'; using defaults.", target);
        }
        return new AppSettings();
    }

    public void Save(string? path = null) {
        try {
            SaveChecked(path);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            // Preferences are best-effort. Assignment transactions use SaveChecked.
            AppLogging.CreateLogger<AppSettings>().LogWarning(ex, "Failed to save settings.");
        }
    }

    internal void SaveChecked(string? path = null) {
        Normalize();
        var target = Path.GetFullPath(path ?? DefaultPath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = $"{target}.{Guid.NewGuid():N}.tmp";
        try {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions));
            File.Move(temp, target, overwrite: true);
        } finally {
            try {
                File.Delete(temp);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // Preserve the original write error.
            }
        }
    }

    void Normalize() {
        ThemeIndex = Math.Clamp(ThemeIndex, 0, 2);
        // Keep existing takeover profiles in wallpaper mode while the selector is disabled.
        DesktopMode = DesktopMode.Wallpaper;
        if (!Enum.IsDefined(PausePolicy))
            PausePolicy = WallpaperPausePolicy.Fullscreen;
        TargetFps = FrameRateLimits.Normalize(TargetFps);
        var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (WallpaperAssignments is not null) {
            foreach (var (key, value) in WallpaperAssignments) {
                if (string.IsNullOrWhiteSpace(key))
                    continue;
                normalized[key.Trim()] = string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
            }
        }
        WallpaperAssignments = normalized;

        var normalizedDisplayFps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (DisplayTargetFps is not null) {
            foreach (var (key, value) in DisplayTargetFps) {
                if (string.IsNullOrWhiteSpace(key) || !FrameRateLimits.IsValid(value))
                    continue;
                normalizedDisplayFps[key.Trim()] = value;
            }
        }
        DisplayTargetFps = normalizedDisplayFps;

        var normalizedDisabled = new HashSet<string>(StringComparer.Ordinal);
        if (DisabledPlugins is not null) {
            foreach (var id in DisabledPlugins) {
                if (!string.IsNullOrWhiteSpace(id))
                    normalizedDisabled.Add(id.Trim());
            }
        }
        DisabledPlugins = normalizedDisabled;
    }

    public static bool GetLaunchAtStartup() {
        if (!OperatingSystem.IsWindows())
            return false;
        return ReadStartupRegistry();
    }

    public static bool SetLaunchAtStartup(bool enabled) {
        if (!OperatingSystem.IsWindows())
            return false;
        return WriteStartupRegistry(enabled);
    }

    [SupportedOSPlatform("windows")]
    static bool ReadStartupRegistry() {
        try {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
            return key?.GetValue(RunValueName) is string value && !string.IsNullOrWhiteSpace(value);
        } catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    static bool WriteStartupRegistry(bool enabled) {
        try {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunRegistryPath, writable: true);
            if (key is null)
                return false;
            if (enabled) {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe))
                    return false;
                key.SetValue(RunValueName, $"\"{exe}\" --silent", RegistryValueKind.String);
            } else {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
            return true;
        } catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) {
            return false;
        }
    }
}
