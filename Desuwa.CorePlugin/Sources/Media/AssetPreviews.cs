using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Desuwa.Framework.Assets;
using Desuwa.Media;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Sources.Media;

internal static class PreviewChrome {
    internal static readonly IBrush Checker = new DrawingBrush {
        Drawing = new GeometryDrawing {
            Brush = new SolidColorBrush(Color.FromArgb(30, 128, 128, 128)),
            Geometry = Geometry.Parse("M0 0H8V8H0Z M8 8H16V16H8Z")
        },
        DestinationRect = new RelativeRect(0, 0, 16, 16, RelativeUnit.Absolute),
        TileMode = TileMode.Tile
    };

    internal static Button IconButton(Icon icon, string name, double size = 32, double iconSize = 16) {
        var button = new Button {
            Width = size, Height = size, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = new FluentIcon { Icon = icon, FontSize = iconSize }
        };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }

    internal static string FormatTime(double seconds) {
        if (!double.IsFinite(seconds) || seconds < 0)
            seconds = 0;
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}" : $"{span.Minutes:00}:{span.Seconds:00}";
    }

    internal static string FormatExtension(string path) =>
        Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
}

internal sealed class ImageViewport : Grid {
    const double MinZoom = 0.1;
    const double MaxZoom = 8.0;

    readonly Border _stage = new() { ClipToBounds = true, Background = Brushes.Transparent };
    readonly Canvas _canvas = new();
    readonly Border _surface = new() { Background = PreviewChrome.Checker };
    readonly Image _image = new() { Stretch = Stretch.Fill };
    readonly ProgressBar _loading = new() { Width = 140, Height = 3, IsIndeterminate = true, IsVisible = false };
    readonly TextBlock _message = new() {
        FontSize = 13, TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Opacity = 0.72, IsVisible = false, Margin = new Thickness(20)
    };
    readonly TranslateTransform _offset = new();
    readonly DispatcherTimer _timer = new();
    AnimatedBitmapPlayer? _player;
    long _lastTick;
    bool _playing = true;
    bool _fit = true;
    double _zoom = 1;
    bool _panning;
    Point _panOrigin;
    Point _panStartOffset;

    internal bool IsAnimated => _player?.IsAnimated == true;
    internal bool IsPlaying => _playing && IsAnimated;
    internal double Zoom => _zoom;
    internal bool IsFit => _fit;
    internal event Action? StateChanged;

    internal ImageViewport() {
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);
        _surface.Child = _image;
        _surface.RenderTransform = _offset;
        _canvas.Children.Add(_surface);
        _stage.Child = _canvas;
        Children.Add(_stage);
        Children.Add(_loading);
        Children.Add(_message);
        _loading.HorizontalAlignment = HorizontalAlignment.Center;
        _loading.VerticalAlignment = VerticalAlignment.Center;

        _timer.Tick += OnTick;
        _stage.SizeChanged += (_, _) => ApplyLayout();
        _stage.PointerWheelChanged += OnWheel;
        _stage.PointerPressed += OnPointerPressed;
        _stage.PointerMoved += OnPointerMoved;
        _stage.PointerReleased += OnPointerReleased;
        _stage.PointerCaptureLost += (_, _) => {
            _panning = false;
            _stage.Cursor = Cursor.Default;
        };
    }

    internal void SetLoading(bool loading) {
        _loading.IsVisible = loading;
        if (loading)
            _message.IsVisible = false;
    }

    internal void ShowError(string text) {
        ClearPlayer();
        _loading.IsVisible = false;
        _message.Text = text;
        _message.IsVisible = true;
        StateChanged?.Invoke();
    }

    internal void SetPlayer(AnimatedBitmapPlayer player, bool resetZoom = true) {
        ClearPlayer();
        _player = player;
        _playing = player.IsAnimated;
        _loading.IsVisible = false;
        _message.IsVisible = false;
        _image.Source = player.Bitmap;
        _surface.IsVisible = true;
        if (resetZoom)
            _fit = true;
        ApplyLayout();
        UpdateTimer();
        StateChanged?.Invoke();
    }

    internal void TogglePlay() {
        if (!IsAnimated)
            return;
        _playing = !_playing;
        UpdateTimer();
        StateChanged?.Invoke();
    }

    internal void ResetFit() {
        _fit = true;
        ApplyLayout();
        StateChanged?.Invoke();
    }

    internal void SetActualSize() => SetZoom(1, center: true);

    internal void StepZoom(double factor) => SetZoom((_fit ? ComputeFitScale() : _zoom) * factor, center: true);

    internal void Pause() {
        if (!_timer.IsEnabled)
            return;
        _timer.Stop();
    }

    internal void Resume() => UpdateTimer();

    internal void ClearPlayer() {
        _timer.Stop();
        _image.Source = null;
        _surface.IsVisible = false;
        _player?.Dispose();
        _player = null;
    }

    double ComputeFitScale() {
        if (_player?.Bitmap.PixelSize is not { Width: > 0, Height: > 0 } size ||
            _stage.Bounds.Width <= 0 || _stage.Bounds.Height <= 0)
            return 1;
        return Math.Min(1, Math.Min(_stage.Bounds.Width / size.Width, _stage.Bounds.Height / size.Height));
    }

    void SetZoom(double next, bool center, Point? pivot = null) {
        if (_player?.Bitmap.PixelSize is not { Width: > 0, Height: > 0 } size)
            return;
        var currentScale = _fit ? ComputeFitScale() : _zoom;
        next = Math.Clamp(next, MinZoom, MaxZoom);
        var anchor = pivot ?? new Point(_stage.Bounds.Width / 2, _stage.Bounds.Height / 2);
        var ratio = currentScale > 0 ? next / currentScale : 1;
        var ox = _offset.X;
        var oy = _offset.Y;
        _fit = false;
        _zoom = next;
        _surface.Width = size.Width * _zoom;
        _surface.Height = size.Height * _zoom;
        if (center) {
            _offset.X = (_stage.Bounds.Width - _surface.Width) / 2;
            _offset.Y = (_stage.Bounds.Height - _surface.Height) / 2;
        } else {
            _offset.X = anchor.X - (anchor.X - ox) * ratio;
            _offset.Y = anchor.Y - (anchor.Y - oy) * ratio;
            ClampOffset();
        }
        StateChanged?.Invoke();
    }

    void ApplyLayout() {
        if (_player?.Bitmap.PixelSize is not { Width: > 0, Height: > 0 } size)
            return;
        var scale = _fit ? ComputeFitScale() : _zoom;
        _zoom = scale;
        _surface.Width = Math.Max(1, size.Width * scale);
        _surface.Height = Math.Max(1, size.Height * scale);
        if (_fit) {
            _offset.X = (_stage.Bounds.Width - _surface.Width) / 2;
            _offset.Y = (_stage.Bounds.Height - _surface.Height) / 2;
        } else {
            ClampOffset();
        }
    }

    void ClampOffset() {
        var vw = _stage.Bounds.Width;
        var vh = _stage.Bounds.Height;
        var sw = _surface.Width;
        var sh = _surface.Height;
        _offset.X = sw <= vw ? (vw - sw) / 2 : Math.Clamp(_offset.X, vw - sw, 0);
        _offset.Y = sh <= vh ? (vh - sh) / 2 : Math.Clamp(_offset.Y, vh - sh, 0);
    }

    void UpdateTimer() {
        if (_player is { IsAnimated: true } player && _playing) {
            _lastTick = Stopwatch.GetTimestamp();
            _timer.Interval = ClampInterval(player.Remaining(1));
            _timer.Start();
        } else {
            _timer.Stop();
        }
    }

    void OnTick(object? sender, EventArgs e) {
        if (_player is not { IsAnimated: true } player || !_playing) {
            _timer.Stop();
            return;
        }
        var now = Stopwatch.GetTimestamp();
        var delta = Stopwatch.GetElapsedTime(_lastTick, now);
        _lastTick = now;
        if (player.Advance(delta, 1))
            _image.InvalidateVisual();
        _timer.Interval = ClampInterval(player.Remaining(1));
    }

    static TimeSpan ClampInterval(TimeSpan remaining) =>
        remaining < TimeSpan.FromMilliseconds(16) ? TimeSpan.FromMilliseconds(16)
        : remaining > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : remaining;

    void OnWheel(object? sender, PointerWheelEventArgs e) {
        if (_player == null)
            return;
        e.Handled = true;
        var factor = e.Delta.Y > 0 ? 1.18 : 1 / 1.18;
        SetZoom((_fit ? ComputeFitScale() : _zoom) * factor, center: false, e.GetPosition(_stage));
    }

    void OnPointerPressed(object? sender, PointerPressedEventArgs e) {
        if (_player == null || !e.GetCurrentPoint(_stage).Properties.IsLeftButtonPressed)
            return;
        if (e.ClickCount == 2) {
            e.Handled = true;
            if (_fit)
                SetZoom(1, center: false, e.GetPosition(_stage));
            else
                ResetFit();
            return;
        }
        if (_surface.Width <= _stage.Bounds.Width + 0.5 && _surface.Height <= _stage.Bounds.Height + 0.5)
            return;
        e.Handled = true;
        _panning = true;
        _panOrigin = e.GetPosition(_stage);
        _panStartOffset = new Point(_offset.X, _offset.Y);
        _stage.Cursor = new Cursor(StandardCursorType.Hand);
        e.Pointer.Capture(_stage);
    }

    void OnPointerMoved(object? sender, PointerEventArgs e) {
        if (!_panning)
            return;
        var delta = e.GetPosition(_stage) - _panOrigin;
        _offset.X = _panStartOffset.X + delta.X;
        _offset.Y = _panStartOffset.Y + delta.Y;
        ClampOffset();
    }

    void OnPointerReleased(object? sender, PointerReleasedEventArgs e) {
        if (!_panning)
            return;
        _panning = false;
        _stage.Cursor = Cursor.Default;
        e.Pointer.Capture(null);
    }
}

internal sealed class ImageAssetPreview : IAssetPreview {
    readonly CancellationTokenSource _lifetime = new();
    readonly ImageViewport _viewport = new();
    readonly Button _play;
    readonly Button _zoomLabel;
    readonly Grid _root;
    bool _disposed;

    public Control View => _root;
    public string? Details { get; private set; }
    public event Action? DetailsChanged;
    public bool CanTogglePlay => _viewport.IsAnimated;
    public void TogglePlay() => _viewport.TogglePlay();

    internal ImageAssetPreview(string path) {
        _play = PreviewChrome.IconButton(Icon.Pause, "暂停动图 (Space)");
        _play.IsVisible = false;
        _play.Click += (_, _) => _viewport.TogglePlay();

        var zoomOut = PreviewChrome.IconButton(Icon.ZoomOut, "缩小");
        zoomOut.Click += (_, _) => _viewport.StepZoom(1 / 1.25);
        _zoomLabel = new Button {
            Content = "适应", MinWidth = 64, Height = 30, Padding = new Thickness(8, 0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(_zoomLabel, "切换适应窗口 / 100%");
        _zoomLabel.Click += (_, _) => {
            if (_viewport.IsFit)
                _viewport.SetActualSize();
            else
                _viewport.ResetFit();
        };
        var zoomIn = PreviewChrome.IconButton(Icon.ZoomIn, "放大");
        zoomIn.Click += (_, _) => _viewport.StepZoom(1.25);
        var fit = PreviewChrome.IconButton(Icon.FullScreenMaximize, "适应窗口");
        fit.Click += (_, _) => _viewport.ResetFit();

        var controls = new Grid {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Margin = new Thickness(4, 6, 4, 0)
        };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _play } };
        var hint = new TextBlock {
            Text = "滚轮缩放 · 双击切换 100% · 放大后拖动平移",
            FontSize = 12, Opacity = 0.62, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(8, 0)
        };
        var right = new StackPanel {
            Orientation = Orientation.Horizontal, Spacing = 2,
            Children = { zoomOut, _zoomLabel, zoomIn, fit }
        };
        Grid.SetColumn(hint, 1);
        Grid.SetColumn(right, 2);
        controls.Children.Add(left);
        controls.Children.Add(hint);
        controls.Children.Add(right);

        _root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(controls, 1);
        _root.Children.Add(_viewport);
        _root.Children.Add(controls);

        _viewport.StateChanged += UpdateControls;
        _ = LoadAsync(path);
    }

    async Task LoadAsync(string path) {
        _viewport.SetLoading(true);
        try {
            var player = await Task.Run(() => {
                _lifetime.Token.ThrowIfCancellationRequested();
                return AnimatedBitmapPlayer.TryLoad(path, out var loaded) ? loaded : null;
            }, _lifetime.Token);
            if (_disposed) {
                player?.Dispose();
                return;
            }
            if (player == null) {
                _viewport.ShowError("无法加载图片，请确认文件完整且格式受支持。");
                return;
            }
            var size = player.Bitmap.PixelSize;
            var ext = PreviewChrome.FormatExtension(path);
            Details = player.IsAnimated
                ? $"{size.Width} × {size.Height} · {player.FrameCount} 帧 · {ext}"
                : $"{size.Width} × {size.Height} · {ext}";
            DetailsChanged?.Invoke();
            _viewport.SetPlayer(player);
        } catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) {
        }
    }

    void UpdateControls() {
        _play.IsVisible = _viewport.IsAnimated;
        _play.Content = new FluentIcon { Icon = _viewport.IsPlaying ? Icon.Pause : Icon.Play, FontSize = 16 };
        var tip = _viewport.IsPlaying ? "暂停动图 (Space)" : "播放动图 (Space)";
        AutomationProperties.SetName(_play, tip);
        ToolTip.SetTip(_play, tip);
        _zoomLabel.Content = _viewport.IsFit ? "适应" : $"{Math.Round(_viewport.Zoom * 100)}%";
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        _viewport.ClearPlayer();
    }
}

internal sealed class VideoAssetPreview : IAssetPreview {
    readonly string _path;
    readonly Grid _root;
    readonly Border _frameHost = new() { Background = PreviewChrome.Checker, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Image _image = new() { Stretch = Stretch.Uniform };
    readonly ProgressBar _loading = new() { Width = 140, Height = 3, IsIndeterminate = true };
    readonly TextBlock _error = new() {
        FontSize = 13, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, Opacity = 0.72, IsVisible = false, Margin = new Thickness(20)
    };
    readonly Button _playButton;
    readonly TextBlock _currentTime = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, MinWidth = 38 };
    readonly TextBlock _totalTime = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, MinWidth = 38, TextAlignment = TextAlignment.Right };
    readonly Slider _timeline = new() { Minimum = 0, Maximum = 1, Value = 0, VerticalAlignment = VerticalAlignment.Center };
    readonly ToggleButton _loopButton;
    readonly Button _muteButton;
    readonly Slider _volume = new() { Minimum = 0, Maximum = 1, Value = 0.65, Width = 72, VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(150) };

    readonly Lock _frameGate = new();
    Bitmap? _pendingBitmap;
    bool _framePosted;
    Bitmap? _currentBitmap;
    FfmpegPlayer? _player;
    VideoInfo _info;
    bool _playing = true;
    bool _muted = true;
    bool _loop = true;
    bool _scrubbing;
    bool _updatingTimeline;
    bool _hasAudio;
    int _divisor = 1;
    bool _disposed;

    public Control View => _root;
    public string? Details { get; private set; }
    public event Action? DetailsChanged;
    public bool CanTogglePlay => _player != null && _info.Error == null;

    internal VideoAssetPreview(string path) {
        _path = path;
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);
        _frameHost.Child = _image;
        _frameHost.IsVisible = false;

        var stage = new Grid { Children = { _frameHost, _loading, _error } };
        _loading.HorizontalAlignment = HorizontalAlignment.Center;
        _loading.VerticalAlignment = VerticalAlignment.Center;

        _playButton = PreviewChrome.IconButton(Icon.Pause, "暂停 (Space)");
        _playButton.Click += (_, _) => TogglePlay();

        _loopButton = new ToggleButton {
            Width = 32, Height = 32, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            IsChecked = true, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = new FluentIcon { Icon = Icon.ArrowRepeatAll, FontSize = 16 }
        };
        AutomationProperties.SetName(_loopButton, "循环播放");
        ToolTip.SetTip(_loopButton, "循环播放");
        _loopButton.IsCheckedChanged += (_, _) => {
            _loop = _loopButton.IsChecked == true;
            PushSettings();
        };

        _muteButton = PreviewChrome.IconButton(Icon.SpeakerMute, "取消静音");
        _muteButton.Click += (_, _) => {
            if (!_hasAudio)
                return;
            _muted = !_muted;
            UpdateAudioUi();
            PushSettings();
        };
        _volume.ValueChanged += (_, _) => {
            if (_muted && _volume.Value > 0 && _hasAudio)
                _muted = false;
            UpdateAudioUi();
            PushSettings();
        };
        AutomationProperties.SetName(_volume, "音量");
        ToolTip.SetTip(_volume, "音量");

        _timeline.AddHandler(InputElement.PointerPressedEvent, (_, _) => _scrubbing = true, RoutingStrategies.Tunnel);
        _timeline.AddHandler(InputElement.PointerReleasedEvent, (_, _) => FinishScrub(), RoutingStrategies.Tunnel);
        _timeline.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => FinishScrub(), RoutingStrategies.Tunnel);
        _timeline.ValueChanged += (_, e) => {
            if (_updatingTimeline)
                return;
            _currentTime.Text = PreviewChrome.FormatTime(e.NewValue);
            if (!_scrubbing && _player != null && _info.Duration > 0)
                _player.Seek(e.NewValue);
        };
        AutomationProperties.SetName(_timeline, "播放进度");
        _currentTime.Text = "00:00";
        _totalTime.Text = "00:00";

        var controls = new Grid {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto,Auto,Auto"),
            ColumnSpacing = 6,
            Margin = new Thickness(4, 8, 4, 0)
        };
        Control[] bar = [_playButton, _currentTime, _timeline, _totalTime, _loopButton, _muteButton, _volume];
        for (int i = 0; i < bar.Length; i++) {
            Grid.SetColumn(bar[i], i);
            controls.Children.Add(bar[i]);
        }

        _root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(controls, 1);
        _root.Children.Add(stage);
        _root.Children.Add(controls);

        _timer.Tick += OnTick;
        UpdateAudioUi();
        StartPlayer();
    }

    VideoSettings CurrentSettings => new(_muted, _volume.Value, 1, _loop, _playing ? 30 : 0, _divisor);

    void StartPlayer() {
        if (!File.Exists(_path)) {
            ShowError("找不到视频文件。");
            return;
        }
        _player = new FfmpegPlayer(_path, CurrentSettings, bridge: null, OnFrame, OnInfo, preview: false);
        _timer.Start();
    }

    void PushSettings() => _player?.Update(CurrentSettings);

    public void TogglePlay() {
        if (_player == null || _info.Error != null)
            return;
        if (!_playing && _info.Ended && _info.Duration > 0)
            _player.Seek(0);
        _playing = !_playing;
        UpdatePlayUi();
        PushSettings();
    }

    void FinishScrub() {
        if (!_scrubbing)
            return;
        _scrubbing = false;
        if (_player != null && _info.Duration > 0)
            _player.Seek(_timeline.Value);
    }

    void OnFrame(VideoFrame frame) {
        _ = ConsumeFrameAsync(frame);
    }

    async Task ConsumeFrameAsync(VideoFrame frame) {
        Bitmap? bitmap = null;
        try {
            using (frame)
                bitmap = await frame.TakeBitmapAsync().ConfigureAwait(false);
        } catch (ObjectDisposedException) {
            return;
        }
        bool shouldPost = false;
        Bitmap? dropped = null;
        lock (_frameGate) {
            if (_disposed) {
                dropped = bitmap;
            } else {
                dropped = _pendingBitmap;
                _pendingBitmap = bitmap;
                if (!_framePosted) {
                    _framePosted = true;
                    shouldPost = true;
                }
            }
        }
        dropped?.Dispose();
        if (shouldPost)
            Dispatcher.UIThread.Post(SwapFrame, DispatcherPriority.Render);
    }

    void SwapFrame() {
        Bitmap? next;
        lock (_frameGate) {
            next = _pendingBitmap;
            _pendingBitmap = null;
            _framePosted = false;
        }
        if (_disposed || next == null) {
            next?.Dispose();
            return;
        }
        _loading.IsVisible = false;
        _error.IsVisible = false;
        _frameHost.IsVisible = true;
        _image.Source = next;
        _currentBitmap?.Dispose();
        _currentBitmap = next;
    }

    void OnInfo(VideoInfo info) => Dispatcher.UIThread.Post(() => ApplyInfo(info));

    void ApplyInfo(VideoInfo info) {
        if (_disposed)
            return;
        if (info.Error != null) {
            ShowError(info.Error);
            return;
        }
        _info = info;
        _hasAudio = info.HasAudio;
        var nextDivisor = Math.Max(info.Width, info.Height) > 1920 ? 2 : 1;
        if (nextDivisor != _divisor) {
            _divisor = nextDivisor;
            PushSettings();
        }
        if (info.Duration > 0) {
            _updatingTimeline = true;
            _timeline.Maximum = info.Duration;
            _timeline.IsEnabled = true;
            _updatingTimeline = false;
            _totalTime.Text = PreviewChrome.FormatTime(info.Duration);
        } else {
            _timeline.IsEnabled = false;
        }
        if (info.Ended && !_loop) {
            _playing = false;
            UpdatePlayUi();
        }
        UpdateAudioUi();
        var ext = PreviewChrome.FormatExtension(_path);
        var parts = new List<string>(3);
        if (info.Width > 0 && info.Height > 0)
            parts.Add($"{info.Width} × {info.Height}");
        if (info.Duration > 0)
            parts.Add(PreviewChrome.FormatTime(info.Duration));
        if (ext.Length != 0)
            parts.Add(ext);
        Details = string.Join(" · ", parts);
        DetailsChanged?.Invoke();
    }

    void OnTick(object? sender, EventArgs e) {
        if (_disposed || _player == null || _scrubbing || _info.Duration <= 0)
            return;
        var position = Math.Clamp(_player.Position, 0, _info.Duration);
        _updatingTimeline = true;
        _timeline.Value = position;
        _updatingTimeline = false;
        _currentTime.Text = PreviewChrome.FormatTime(position);
    }

    void UpdatePlayUi() {
        _playButton.Content = new FluentIcon { Icon = _playing ? Icon.Pause : Icon.Play, FontSize = 16 };
        var tip = _playing ? "暂停 (Space)" : "播放 (Space)";
        AutomationProperties.SetName(_playButton, tip);
        ToolTip.SetTip(_playButton, tip);
    }

    void UpdateAudioUi() {
        _muteButton.IsEnabled = _hasAudio;
        _volume.IsEnabled = _hasAudio;
        var silent = !_hasAudio || _muted || _volume.Value <= 0.001;
        _muteButton.Content = new FluentIcon { Icon = silent ? Icon.SpeakerMute : Icon.Speaker2, FontSize = 16 };
        var tip = !_hasAudio ? "此视频没有音轨" : silent ? "取消静音" : "静音";
        AutomationProperties.SetName(_muteButton, tip);
        ToolTip.SetTip(_muteButton, tip);
    }

    void ShowError(string message) {
        _timer.Stop();
        _loading.IsVisible = false;
        _frameHost.IsVisible = false;
        _error.Text = message;
        _error.IsVisible = true;
        _playButton.IsEnabled = false;
        _timeline.IsEnabled = false;
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
        _player?.Dispose();
        _player = null;
        Bitmap? pending;
        lock (_frameGate) {
            pending = _pendingBitmap;
            _pendingBitmap = null;
        }
        pending?.Dispose();
        _image.Source = null;
        _currentBitmap?.Dispose();
        _currentBitmap = null;
    }
}

internal sealed class AlbumAssetPreview : IAssetPreview {
    readonly string _folder;
    readonly CancellationTokenSource _lifetime = new();
    readonly ImageViewport _viewport = new();
    readonly Button _prev;
    readonly Button _next;
    readonly Button _autoPlay;
    readonly Button _playAnim;
    readonly TextBlock _counter = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, MinWidth = 48, TextAlignment = TextAlignment.Center };
    readonly TextBlock _fileName = new() { FontSize = 12, Opacity = 0.72, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Button _zoomLabel;
    readonly ListBox _strip;
    readonly Grid _root;
    readonly DispatcherTimer _slideshow = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly SemaphoreSlim _thumbGate = new(2, 2);

    string[] _files = [];
    int _index;
    bool _playingShow;
    bool _updatingStrip;
    CancellationTokenSource? _imageLoad;
    bool _disposed;

    public Control View => _root;
    public string? Details { get; private set; }
    public event Action? DetailsChanged;
    public bool CanTogglePlay => _files.Length > 1 || _viewport.IsAnimated;

    internal AlbumAssetPreview(string folder) {
        _folder = folder;
        _prev = PreviewChrome.IconButton(Icon.ChevronLeft, "上一张 (←)");
        _prev.Click += (_, _) => Step(-1);
        _next = PreviewChrome.IconButton(Icon.ChevronRight, "下一张 (→)");
        _next.Click += (_, _) => Step(1);
        _autoPlay = PreviewChrome.IconButton(Icon.SlidePlay, "自动播放 (Space)");
        _autoPlay.Click += (_, _) => TogglePlay();
        _playAnim = PreviewChrome.IconButton(Icon.Pause, "暂停动图");
        _playAnim.IsVisible = false;
        _playAnim.Click += (_, _) => _viewport.TogglePlay();

        var zoomOut = PreviewChrome.IconButton(Icon.ZoomOut, "缩小");
        zoomOut.Click += (_, _) => _viewport.StepZoom(1 / 1.25);
        _zoomLabel = new Button {
            Content = "适应", MinWidth = 56, Height = 30, Padding = new Thickness(6, 0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center
        };
        _zoomLabel.Click += (_, _) => {
            if (_viewport.IsFit) _viewport.SetActualSize();
            else _viewport.ResetFit();
        };
        var zoomIn = PreviewChrome.IconButton(Icon.ZoomIn, "放大");
        zoomIn.Click += (_, _) => _viewport.StepZoom(1.25);

        var controls = new Grid {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,*,Auto,Auto,Auto,Auto"),
            ColumnSpacing = 4,
            Margin = new Thickness(4, 6, 4, 0)
        };
        Control[] bar = [_prev, _counter, _next, _autoPlay, _fileName, _playAnim, zoomOut, _zoomLabel, zoomIn];
        for (int i = 0; i < bar.Length; i++) {
            Grid.SetColumn(bar[i], i);
            controls.Children.Add(bar[i]);
        }

        _strip = new ListBox {
            Height = 56, Margin = new Thickness(0, 6, 0, 0),
            Background = Brushes.Transparent,
            ItemsPanel = new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal }),
            IsVisible = false
        };
        _strip.Styles.Add(new Style(s => s.OfType<ListBoxItem>()) {
            Setters = {
                new Setter(TemplatedControl.PaddingProperty, new Thickness(3)),
                new Setter(Layoutable.MinWidthProperty, 0d),
                new Setter(Layoutable.MinHeightProperty, 0d),
                new Setter(Layoutable.MarginProperty, new Thickness(0, 0, 4, 0)),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(5))
            }
        });
        ScrollViewer.SetHorizontalScrollBarVisibility(_strip, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_strip, ScrollBarVisibility.Disabled);
        _strip.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((path, _) =>
            string.IsNullOrEmpty(path) ? null : new AlbumThumb(path, _thumbGate, _lifetime.Token));
        _strip.SelectionChanged += (_, _) => {
            if (!_updatingStrip && _strip.SelectedIndex >= 0 && _strip.SelectedIndex < _files.Length)
                ShowAt(_strip.SelectedIndex);
        };

        _root = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto") };
        Grid.SetRow(_strip, 1);
        Grid.SetRow(controls, 2);
        _root.Children.Add(_viewport);
        _root.Children.Add(_strip);
        _root.Children.Add(controls);

        _slideshow.Tick += (_, _) => {
            if (_files.Length > 1)
                Step(1);
        };
        _viewport.StateChanged += UpdateZoomUi;
        _ = ScanAsync();
    }

    public void TogglePlay() {
        if (_files.Length > 1) {
            _playingShow = !_playingShow;
            if (_playingShow)
                _slideshow.Start();
            else
                _slideshow.Stop();
            UpdateAutoPlayUi();
        } else if (_viewport.IsAnimated) {
            _viewport.TogglePlay();
        }
    }

    public bool HandleKey(KeyEventArgs e) {
        if (_files.Length <= 1 || e.KeyModifiers != KeyModifiers.None)
            return false;
        if (e.Key == Key.Left) {
            Step(-1);
            return true;
        }
        if (e.Key == Key.Right) {
            Step(1);
            return true;
        }
        return false;
    }

    void Step(int delta) {
        if (_files.Length <= 1)
            return;
        ShowAt((_index + delta + _files.Length) % _files.Length);
    }

    async Task ScanAsync() {
        _viewport.SetLoading(true);
        var files = await Task.Run(() => MediaFiles.ScanImages(_folder), _lifetime.Token);
        if (_disposed)
            return;
        _files = files;
        if (_files.Length == 0) {
            _viewport.ShowError("该文件夹中没有可读取的图片。");
            return;
        }
        _prev.IsEnabled = _next.IsEnabled = _autoPlay.IsEnabled = _files.Length > 1;
        _strip.IsVisible = _files.Length > 1;
        _strip.ItemsSource = _files;
        ShowAt(0);
    }

    async void ShowAt(int index) {
        _index = index;
        var path = _files[index];
        _counter.Text = $"{index + 1} / {_files.Length}";
        _fileName.Text = Path.GetFileName(path);
        ToolTip.SetTip(_fileName, path);
        _updatingStrip = true;
        _strip.SelectedIndex = index;
        _strip.ScrollIntoView(index);
        _updatingStrip = false;

        _imageLoad?.Cancel();
        using var request = _imageLoad = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _viewport.SetLoading(true);
        try {
            var player = await Task.Run(() => {
                request.Token.ThrowIfCancellationRequested();
                return AnimatedBitmapPlayer.TryLoad(path, out var loaded) ? loaded : null;
            }, request.Token);
            if (request.IsCancellationRequested || _disposed) {
                player?.Dispose();
                return;
            }
            if (player == null) {
                _viewport.ShowError($"无法读取图片：{Path.GetFileName(path)}");
                return;
            }
            var size = player.Bitmap.PixelSize;
            Details = $"{_files.Length} 张图片 · {size.Width} × {size.Height} · {Path.GetFileName(path)}";
            DetailsChanged?.Invoke();
            _viewport.SetPlayer(player, resetZoom: true);
        } catch (OperationCanceledException) when (request.IsCancellationRequested) {
        } finally {
            if (_imageLoad == request)
                _imageLoad = null;
        }
    }

    void UpdateAutoPlayUi() {
        _autoPlay.Content = new FluentIcon { Icon = _playingShow ? Icon.Pause : Icon.SlidePlay, FontSize = 16 };
        var tip = _playingShow ? "停止自动播放 (Space)" : "自动播放 (Space)";
        AutomationProperties.SetName(_autoPlay, tip);
        ToolTip.SetTip(_autoPlay, tip);
    }

    void UpdateZoomUi() {
        _playAnim.IsVisible = _viewport.IsAnimated;
        _playAnim.Content = new FluentIcon { Icon = _viewport.IsPlaying ? Icon.Pause : Icon.Play, FontSize = 16 };
        _zoomLabel.Content = _viewport.IsFit ? "适应" : $"{Math.Round(_viewport.Zoom * 100)}%";
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _slideshow.Stop();
        _imageLoad?.Cancel();
        _lifetime.Cancel();
        _lifetime.Dispose();
        _thumbGate.Dispose();
        _viewport.ClearPlayer();
    }

    sealed class AlbumThumb : Border {
        readonly Image _image = new() { Stretch = Stretch.UniformToFill };
        CancellationTokenSource? _loading;
        Bitmap? _bitmap;

        internal AlbumThumb(string path, SemaphoreSlim gate, CancellationToken lifetime) {
            Width = 64;
            Height = 44;
            CornerRadius = new CornerRadius(4);
            ClipToBounds = true;
            Background = PreviewChrome.Checker;
            Child = _image;
            ToolTip.SetTip(this, Path.GetFileName(path));
            Loaded += (_, _) => _ = LoadAsync(path, gate, lifetime);
            Unloaded += (_, _) => Cancel();
        }

        async Task LoadAsync(string path, SemaphoreSlim gate, CancellationToken lifetime) {
            Cancel();
            using var request = _loading = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            bool entered = false;
            try {
                await gate.WaitAsync(request.Token);
                entered = true;
                var bitmap = await PreviewFrame.ImageAsync(path, request.Token);
                if (request.IsCancellationRequested) {
                    bitmap.Dispose();
                    return;
                }
                _bitmap = bitmap;
                _image.Source = bitmap;
            } catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException or InvalidDataException or UnauthorizedAccessException) {
            } finally {
                if (entered) {
                    try { gate.Release(); } catch (ObjectDisposedException) { }
                }
                if (_loading == request)
                    _loading = null;
            }
        }

        void Cancel() {
            _loading?.Cancel();
            _loading = null;
            _image.Source = null;
            _bitmap?.Dispose();
            _bitmap = null;
        }
    }
}
