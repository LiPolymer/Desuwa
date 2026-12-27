using Avalonia.Media.Imaging;

namespace Desuwa.Media;

public static class VideoProbe {
    public static VideoInfo Describe(string path, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        using var input = new FfmpegInput(path, 0, true, false, () => token.IsCancellationRequested);
        var swap = input.Rotation is 90 or 270;
        return new(swap ? input.Height : input.Width, swap ? input.Width : input.Height,
            input.Duration, false, null, null, input.HasAudio);
    }

    public static async Task<Bitmap> FirstFrameAsync(string path, CancellationToken token, bool disableAlpha = false) {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(path))
            throw new FileNotFoundException("找不到视频文件。", path);
        var result = new TaskCompletionSource<VideoFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var player = new FfmpegPlayer(path, new VideoSettings(true, 0, 1, false, 60), null,
            frame => {
                if (!result.TrySetResult(frame))
                    frame.Dispose();
            }, info => {
                if (info.Error != null || info.Ended)
                    result.TrySetException(new InvalidDataException(info.Error ?? "未能读取视频画面。"));
            }, preview: true, disableAlpha: disableAlpha);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var registration = timeout.Token.Register(() => result.TrySetCanceled(timeout.Token));
        try {
            using var frame = await result.Task.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return await frame.TakeBitmapAsync().ConfigureAwait(false);
        } catch (OperationCanceledException ex) when (!token.IsCancellationRequested) {
            throw new InvalidDataException("未能及时读取视频画面，请确认文件包含可播放的视频轨道。", ex);
        }
    }
}
