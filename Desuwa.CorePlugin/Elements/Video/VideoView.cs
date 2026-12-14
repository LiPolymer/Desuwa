using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Elements.Video;

public sealed class VideoView : Control, IElementView<VideoElement> {
    static readonly Size DefaultSize = new(480, 270);
    static readonly IBrush PlaceholderFill = new SolidColorBrush(Color.FromArgb(90, 28, 30, 38));
    static readonly Pen PlaceholderBorder = new(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 1);
    static readonly IBrush PlaceholderText = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255));

    VideoElement? _element;
    ElementContext? _context;
    WindowsVideoPlayer? _player;
    string? _loadedPath;
    bool _unsupported;
    bool _ticking;

    public long TransferredFrames { get; private set; }
    public bool IsReady => OperatingSystem.IsWindows() && _player is { IsReady: true, HasError: false };
    public bool HasError => _unsupported || OperatingSystem.IsWindows() && _player is { HasError: true };

    public void Mount(VideoElement element, ElementContext context) {
        _element = element;
        _context = context;
        element.PropertyChanged += OnElementChanged;
        context.PausedChanged += OnPausedChanged;
        if (VisualRoot != null)
            EnsurePlayerAndLoad();
    }

    public void Unmount() {
        StopTicking();
        if (_context != null)
            _context.PausedChanged -= OnPausedChanged;
        if (_element != null)
            _element.PropertyChanged -= OnElementChanged;
        DisposePlayer();
        _element = null;
        _context = null;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        EnsurePlayerAndLoad();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        StopTicking();
        if (OperatingSystem.IsWindows())
            _player?.SetPaused(true);
        base.OnDetachedFromVisualTree(e);
    }

    void OnPausedChanged(bool paused) {
        if (OperatingSystem.IsWindows())
            _player?.SetPaused(paused);
        UpdateTicking();
    }

    void OnElementChanged(object? sender, PropertyChangedEventArgs e) {
        if (_element is not { } element)
            return;

        if (e.PropertyName == nameof(VideoElement.Path)) {
            Reload();
            InvalidateMeasure();
            return;
        }

        if (OperatingSystem.IsWindows() && _player != null) {
            switch (e.PropertyName) {
                case nameof(VideoElement.IsMuted):
                    _player.SetMuted(_context?.Purpose == ScenePurpose.Preview || element.IsMuted);
                    break;
                case nameof(VideoElement.Volume):
                    _player.SetVolume(element.Volume);
                    break;
                case nameof(VideoElement.PlaybackSpeed):
                    _player.SetPlaybackSpeed(element.PlaybackSpeed);
                    break;
                case nameof(VideoElement.IsLooping):
                    _player.SetLoop(element.IsLooping);
                    break;
            }
        }
        InvalidateVisual();
    }

    void EnsurePlayerAndLoad() {
        if (_element is null || VisualRoot == null)
            return;
        if (!OperatingSystem.IsWindows()) {
            _unsupported = true;
            _element.SetMetadata(0, 0, 0, "视频壁纸仅支持 Windows 平台。");
            InvalidateVisual();
            return;
        }
        if (_player == null) {
            try {
                var player = new WindowsVideoPlayer();
                player.FrameReady += OnPlayerFrameReady;
                player.MetadataChanged += OnPlayerMetadataChanged;
                player.ErrorChanged += OnPlayerErrorChanged;
                _player = player;
            } catch (Exception ex) when (ex is COMException or EntryPointNotFoundException or DllNotFoundException or PlatformNotSupportedException) {
                _unsupported = true;
                _element.SetMetadata(0, 0, 0, $"无法初始化视频解码器：{ex.Message}");
                InvalidateVisual();
                return;
            }
        }
        if (OperatingSystem.IsWindows() && _player != null)
            _player.SetPaused(_context?.IsPaused == true);
        Reload();
        UpdateTicking();
        InvalidateVisual();
    }

    void Reload() {
        if (_element is not { } element || _player is not { } player || !OperatingSystem.IsWindows())
            return;
        var path = element.Path ?? string.Empty;
        if (_loadedPath == path)
            return;
        _loadedPath = path;
        player.SetPaused(_context?.IsPaused == true);
        player.SetMuted(_context?.Purpose == ScenePurpose.Preview || element.IsMuted);
        player.SetVolume(element.Volume);
        player.SetPlaybackSpeed(element.PlaybackSpeed);
        player.SetLoop(element.IsLooping);
        player.Load(path);
        UpdateTicking();
        InvalidateVisual();
    }

    void OnPlayerFrameReady() {
        TransferredFrames++;
        InvalidateMeasure();
        InvalidateVisual();
        _context?.InvalidatePresentation();
        UpdateTicking();
    }

    void OnPlayerMetadataChanged() {
        if (_element is null || _player is null || !OperatingSystem.IsWindows())
            return;
        var error = _player.HasError ? "无法播放该视频，请确认文件存在且系统支持该格式。" : null;
        _element.SetMetadata(_player.VideoWidth, _player.VideoHeight, _player.DurationSeconds, error);
        InvalidateMeasure();
        UpdateTicking();
    }

    void OnPlayerErrorChanged() {
        OnPlayerMetadataChanged();
        InvalidateVisual();
    }

    void UpdateTicking() {
        bool shouldTick = VisualRoot != null && _context != null && !_context.IsPaused &&
            OperatingSystem.IsWindows() && _player is { IsReady: true, HasError: false };
        if (shouldTick && !_ticking) {
            _ticking = true;
            _context!.FrameTick += OnFrameTick;
        } else if (!shouldTick && _ticking) {
            StopTicking();
        }
    }

    void StopTicking() {
        if (_ticking && _context != null)
            _context.FrameTick -= OnFrameTick;
        _ticking = false;
    }

    void OnFrameTick(TimeSpan delta) {
        if (OperatingSystem.IsWindows() && _player != null && _player.TryTransferFrame()) {
            TransferredFrames++;
            InvalidateVisual();
            _context?.InvalidatePresentation();
        }
    }

    void DisposePlayer() {
        if (OperatingSystem.IsWindows() && _player != null) {
            _player.FrameReady -= OnPlayerFrameReady;
            _player.MetadataChanged -= OnPlayerMetadataChanged;
            _player.ErrorChanged -= OnPlayerErrorChanged;
            _player.Dispose();
        }
        _player = null;
        _loadedPath = null;
    }

    protected override Size MeasureOverride(Size availableSize) {
        var infW = double.IsInfinity(availableSize.Width);
        var infH = double.IsInfinity(availableSize.Height);
        if (!infW && !infH)
            return availableSize;
        if (OperatingSystem.IsWindows() && _player is { VideoWidth: > 0, VideoHeight: > 0 }) {
            var aspect = (double)_player.VideoWidth / _player.VideoHeight;
            if (infW && infH)
                return new Size(DefaultSize.Width, Math.Round(DefaultSize.Width / aspect));
            return infW
                ? new Size(Math.Round(availableSize.Height * aspect), availableSize.Height)
                : new Size(availableSize.Width, Math.Round(availableSize.Width / aspect));
        }
        return new Size(
            infW ? DefaultSize.Width : availableSize.Width,
            infH ? DefaultSize.Height : availableSize.Height);
    }

    public override void Render(DrawingContext context) {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        using var clip = context.PushClip(bounds);

        if (OperatingSystem.IsWindows() && _player?.Bitmap is { Size: { Width: > 0, Height: > 0 } natural } bitmap &&
            _element is { } element) {
            var fitted = element.Stretch.CalculateSize(bounds.Size, natural);
            var x = element.AlignmentX switch {
                AlignmentX.Left => 0,
                AlignmentX.Right => bounds.Width - fitted.Width,
                _ => (bounds.Width - fitted.Width) / 2
            };
            var y = element.AlignmentY switch {
                AlignmentY.Top => 0,
                AlignmentY.Bottom => bounds.Height - fitted.Height,
                _ => (bounds.Height - fitted.Height) / 2
            };
            context.DrawImage(bitmap, new Rect(x, y, fitted.Width, fitted.Height));
            return;
        }

        context.DrawRectangle(PlaceholderFill, PlaceholderBorder, new RoundedRect(bounds.Deflate(0.5), 8));
        var label = _unsupported
            ? "当前环境不支持视频播放"
            : string.IsNullOrWhiteSpace(_element?.Path)
                ? "尚未选择视频"
                : OperatingSystem.IsWindows() && _player?.HasError == true
                    ? "无法播放该视频"
                    : "正在加载视频…";
        var formatted = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 13, PlaceholderText);
        context.DrawText(formatted, new Point((bounds.Width - formatted.Width) / 2, (bounds.Height - formatted.Height) / 2));
    }
}
