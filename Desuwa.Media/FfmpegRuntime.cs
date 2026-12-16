using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Desuwa.Media;

internal static unsafe class FfmpegRuntime {
    internal const string Installation =
        "请在程序旁的 ffmpeg 目录放置同架构的 FFmpeg 7.1 LGPL 共享库（见运行文档）。";
    static readonly Lazy<bool> Loaded = new(Load);
    internal static void EnsureLoaded() => _ = Loaded.Value;

    static bool Load() {
        string directory = Path.GetFullPath(Environment.GetEnvironmentVariable("DESUWA_FFMPEG_DIR")
            ?? Path.Combine(AppContext.BaseDirectory, "ffmpeg"));
        ffmpeg.RootPath = directory;
        foreach (var (name, version) in new (string, int)[] {
            ("avutil", 59), ("swresample", 5), ("swscale", 8), ("avcodec", 61),
            ("avformat", 61), ("avfilter", 10)
        }) {
            var file = Path.Combine(directory, OperatingSystem.IsWindows() ? $"{name}-{version}.dll" : $"lib{name}.so.{version}");
            if (!File.Exists(file))
                throw new DllNotFoundException(file);
            NativeLibrary.Load(file, typeof(FfmpegRuntime).Assembly,
                DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.SafeDirectories);
        }
        if (!ffmpeg.avcodec_license().StartsWith("LGPL", StringComparison.Ordinal) ||
            !ffmpeg.avformat_license().StartsWith("LGPL", StringComparison.Ordinal) ||
            !ffmpeg.avfilter_license().StartsWith("LGPL", StringComparison.Ordinal))
            throw new NotSupportedException($"此视频后端只接受明确的 LGPL 构建。{Installation}");
        return true;
    }

    internal static int Check(int status, string operation) {
        if (status >= 0)
            return status;
        byte* message = stackalloc byte[256];
        ffmpeg.av_strerror(status, message, 256);
        throw new InvalidDataException($"{operation}：{Marshal.PtrToStringUTF8((nint)message)}");
    }
}
