using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Extensions.Logging;

namespace Desuwa.Services;

internal static class ShellLauncher {
    internal static bool OpenUrl(string? url, ILogger? logger = null) {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
            return false;
        return Open(uri.AbsoluteUri, logger);
    }

    internal static bool Open(string target, ILogger? logger = null) {
        try {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
            return true;
        } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException) {
            (logger ?? AppLogging.CreateLogger("ShellLauncher")).LogWarning(ex, "Failed to open '{Target}'.", target);
            return false;
        }
    }

    internal static bool RevealInExplorer(string filePath, ILogger? logger = null) {
        try {
            if (OperatingSystem.IsWindows() && File.Exists(filePath)) {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true })?.Dispose();
                return true;
            }
            if (Path.GetDirectoryName(filePath) is { } dir && Directory.Exists(dir))
                return Open(dir, logger);
            return false;
        } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException) {
            (logger ?? AppLogging.CreateLogger("ShellLauncher")).LogWarning(ex, "Failed to reveal '{FilePath}'.", filePath);
            return false;
        }
    }
}
