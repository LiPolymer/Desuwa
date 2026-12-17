using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Desuwa.CorePlugin.Sources.MediaSession;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Elements.NowPlaying;

public sealed class NowPlayingView : UserControl, IElementView<NowPlayingElement> {
    const double DefaultCardWidth = 320;
    const double DefaultCompactWidth = 320;
    const double VinylSpinDegPerSec = 36.0;
    static readonly Color DefaultAccentColor = Color.Parse("#60A5FA");
    static readonly Color PreviewAccentColor = Color.Parse("#818CF8");

    static readonly MediaSessionSnapshot PreviewSnapshot = new(
        MediaPlaybackState.Playing,
        "Midnight Echoes",
        "Aurora · Nocturne",
        "Nocturne (Deluxe)",
        "Preview",
        TimeSpan.FromSeconds(84),
        TimeSpan.FromSeconds(225),
        DateTimeOffset.UtcNow,
        null,
        PreviewAccentColor,
        0);

    readonly Avalonia.Controls.Grid _root = new();
    readonly Border _coverHost = new() {
        ClipToBounds = true,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly Avalonia.Controls.Image _coverImage = new() {
        Stretch = Stretch.UniformToFill,
        IsVisible = false
    };
    readonly FallbackArt _fallbackArt = new();
    readonly VinylDiscView _vinylDisc = new() {
        Width = 78,
        Height = 78,
        VerticalAlignment = VerticalAlignment.Center
    };

    readonly TextBlock _titleText = new() {
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1
    };
    readonly TextBlock _artistText = new() {
        Opacity = 0.78,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1
    };
    readonly TextBlock _albumText = new() {
        Opacity = 0.58,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1
    };
    readonly TextBlock _elapsedText = new() { Opacity = 0.65 };
    readonly TextBlock _durationText = new() { Opacity = 0.65, HorizontalAlignment = HorizontalAlignment.Right };
    readonly TextBlock _compactTimeText = new() {
        Opacity = 0.68,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly TextBlock _statusText = new();

    readonly SolidColorBrush _statusDotBrush = new(Color.FromArgb(110, 255, 255, 255));
    readonly Ellipse _statusDot = new() {
        Width = 6,
        Height = 6,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly Border _statusBadge = new() {
        CornerRadius = new CornerRadius(999),
        Padding = new Thickness(7, 2),
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly RoundedProgressControl _progressBar = new() { Height = 4 };

    readonly StackPanel _infoStack = new() { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
    readonly Avalonia.Controls.Grid _headerRow = new() {
        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
        ColumnSpacing = 8
    };
    readonly StackPanel _progressSection = new() {
        Spacing = 4,
        Margin = new Thickness(0, 6, 0, 0)
    };
    readonly Avalonia.Controls.Grid _timeRow = new() {
        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
        ColumnSpacing = 8
    };
    readonly StackPanel _compactRight = new() {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        VerticalAlignment = VerticalAlignment.Center
    };

    NowPlayingElement? _element;
    ElementContext? _context;
    MediaSessionService? _service;
    MediaSessionSnapshot _snapshot = MediaSessionSnapshot.Empty;

    IDisposable? _foregroundBinding;
    IDisposable? _titleStyle;
    IDisposable? _artistStyle;
    IDisposable? _albumStyle;
    IDisposable? _elapsedStyle;
    IDisposable? _durationStyle;
    IDisposable? _compactTimeStyle;
    IDisposable? _statusStyle;

    NowPlayingLayout? _builtLayout;
    SceneWakeup? _progressWakeup;
    bool _serviceSubscribed;
    bool _frameTickSubscribed;
    bool _hostHidden;
    int _loadedCoverRevision = -1;
    int _lastRenderedSecond = -1;
    double _vinylAngle;
    Bitmap? _coverBitmap;
    CancellationTokenSource? _coverDecodeCts;

    public NowPlayingView() {
        var coverStack = new Avalonia.Controls.Grid();
        coverStack.Children.Add(_fallbackArt);
        coverStack.Children.Add(_coverImage);
        _coverHost.Child = coverStack;
        _coverHost.BorderThickness = new Thickness(1);
        _coverHost.BorderBrush = new SolidColorBrush(Color.FromArgb(32, 255, 255, 255));

        _statusDot.Fill = _statusDotBrush;
        _statusBadge.Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
        _statusBadge.Child = new StackPanel {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _statusDot, _statusText }
        };

        _timeRow.Children.Add(_elapsedText);
        _timeRow.Children.Add(_durationText);
        Avalonia.Controls.Grid.SetColumn(_durationText, 1);

        _progressSection.Children.Add(_progressBar);
        _progressSection.Children.Add(_timeRow);

        Content = _root;
    }

    public void Mount(NowPlayingElement element, ElementContext context) {
        _element = element;
        _context = context;
        _builtLayout = null;
        _loadedCoverRevision = -1;
        _lastRenderedSecond = -1;
        _vinylAngle = IsPreviewPurpose(context.Purpose) ? -12.0 : 0.0;
        _vinylDisc.SetAngle(_vinylAngle);

        _foregroundBinding = this.Bind(ForegroundProperty, this.GetResourceObservable("TextFillColorPrimaryBrush"));
        _titleStyle = TextStyle.Bind(_titleText, defaultFontSize: 15, defaultFontWeight: FontWeight.SemiBold);
        _artistStyle = TextStyle.Bind(_artistText, defaultFontSize: 12.5);
        _albumStyle = TextStyle.Bind(_albumText, defaultFontSize: 11.5);
        _elapsedStyle = TextStyle.Bind(_elapsedText, defaultFontSize: 11);
        _durationStyle = TextStyle.Bind(_durationText, defaultFontSize: 11);
        _compactTimeStyle = TextStyle.Bind(_compactTimeText, defaultFontSize: 11);
        _statusStyle = TextStyle.Bind(_statusText, defaultFontSize: 10.5, defaultFontWeight: FontWeight.Medium);

        element.PropertyChanged += OnSettingsChanged;
        context.PausedChanged += OnPausedChanged;

        if (!IsPreviewPurpose(context.Purpose)) {
            _service = context.Services.GetService(typeof(MediaSessionService)) as MediaSessionService
                ?? throw new InvalidOperationException("NowPlaying requires the session MediaSessionService.");
            UpdateServiceSubscription();
            _snapshot = _service.Current;
        } else {
            _snapshot = PreviewSnapshot;
        }

        Render();
    }

    public void Unmount() {
        UnsubscribeService();
        UnsubscribeFrameTick();
        _progressWakeup?.Dispose();
        _progressWakeup = null;

        if (_context != null) {
            _context.PausedChanged -= OnPausedChanged;
            RestoreHostVisibility(_context);
        }
        if (_element != null)
            _element.PropertyChanged -= OnSettingsChanged;

        CancelCoverDecode();
        DisposeCoverBitmap();

        _titleStyle?.Dispose();
        _artistStyle?.Dispose();
        _albumStyle?.Dispose();
        _elapsedStyle?.Dispose();
        _durationStyle?.Dispose();
        _compactTimeStyle?.Dispose();
        _statusStyle?.Dispose();
        _foregroundBinding?.Dispose();

        _titleStyle = null;
        _artistStyle = null;
        _albumStyle = null;
        _elapsedStyle = null;
        _durationStyle = null;
        _compactTimeStyle = null;
        _statusStyle = null;
        _foregroundBinding = null;
        _element = null;
        _context = null;
        _service = null;
        _builtLayout = null;
    }

    static bool IsPreviewPurpose(ScenePurpose purpose) =>
        purpose is ScenePurpose.Preview or ScenePurpose.Thumbnail;

    void OnPausedChanged(bool _) {
        UpdateServiceSubscription();
        UpdateFrameTickSubscription();
    }

    void OnSettingsChanged(object? sender, PropertyChangedEventArgs e) => Render();

    void OnSessionUpdated(MediaSessionSnapshot snapshot) {
        _snapshot = snapshot;
        Render();
    }

    void UpdateServiceSubscription() {
        bool need = _service != null && _context is { IsPaused: false } && !IsPreviewPurpose(_context.Purpose);
        if (need && !_serviceSubscribed) {
            _serviceSubscribed = true;
            _service!.Updated += OnSessionUpdated;
            _snapshot = _service.Current;
        } else if (!need && _serviceSubscribed) {
            UnsubscribeService();
        }
    }

    void UnsubscribeService() {
        if (_serviceSubscribed && _service != null)
            _service.Updated -= OnSessionUpdated;
        _serviceSubscribed = false;
    }

    void UpdateFrameTickSubscription() {
        bool activePlaying = _element != null &&
                             _context is { IsPaused: false } &&
                             !IsPreviewPurpose(_context.Purpose) &&
                             _snapshot.State == MediaPlaybackState.Playing;

        bool needVinylTick = activePlaying && _element!.Layout == NowPlayingLayout.Vinyl;
        bool needProgressWakeup = activePlaying && !needVinylTick &&
                                  _element!.ShowProgress && _snapshot.Duration > TimeSpan.Zero;

        if (needVinylTick && !_frameTickSubscribed) {
            _frameTickSubscribed = true;
            _context!.FrameTick += OnFrameTick;
        } else if (!needVinylTick && _frameTickSubscribed) {
            UnsubscribeFrameTick();
        }

        if (needProgressWakeup) {
            _progressWakeup ??= _context!.Clock.CreateWakeup(OnProgressWakeup);
            _progressWakeup.Schedule(TimeSpan.FromMilliseconds(250));
        } else {
            _progressWakeup?.Cancel();
        }
    }

    void OnProgressWakeup() {
        if (_element is not { } element || _context is null || _context.IsPaused ||
            IsPreviewPurpose(_context.Purpose) || _snapshot.State != MediaPlaybackState.Playing ||
            element.Layout == NowPlayingLayout.Vinyl || !element.ShowProgress || _snapshot.Duration <= TimeSpan.Zero)
            return;

        if (UpdateProgress(DateTimeOffset.UtcNow))
            _context.InvalidatePresentation();

        _progressWakeup?.Schedule(TimeSpan.FromMilliseconds(250));
    }

    void UnsubscribeFrameTick() {
        if (_frameTickSubscribed && _context != null)
            _context.FrameTick -= OnFrameTick;
        _frameTickSubscribed = false;
    }

    void OnFrameTick(TimeSpan delta) {
        if (_element is not { } element || _context is null)
            return;

        bool changed = false;
        if (element.Layout == NowPlayingLayout.Vinyl && _snapshot.State == MediaPlaybackState.Playing) {
            _vinylAngle = (_vinylAngle + delta.TotalSeconds * VinylSpinDegPerSec) % 360.0;
            _vinylDisc.SetAngle(_vinylAngle);
            changed = true;
        }

        if (element.ShowProgress && _snapshot.Duration > TimeSpan.Zero && UpdateProgress(DateTimeOffset.UtcNow))
            changed = true;

        if (changed)
            _context.InvalidatePresentation();
    }

    void Render() {
        if (_element is not { } element || _context is not { } context)
            return;

        bool isPreview = IsPreviewPurpose(context.Purpose);
        var active = isPreview ? PreviewSnapshot : _snapshot;
        bool hasMedia = isPreview || active.HasActiveMedia;

        // Hide cleanly when idle in Runtime if HideWhenIdle is enabled; keep selectable in Editor.
        bool shouldHideHost = !isPreview && element.HideWhenIdle && !hasMedia && context.Purpose == ScenePurpose.Runtime;
        ApplyHostVisibility(context, shouldHideHost);

        EnsureLayout(element.Layout);
        UpdateCoverImage(active, isPreview);

        Color accent = element.UseCoverAccent && active.CoverAccent is { } coverAccent
            ? coverAccent
            : DefaultAccentColor;
        _progressBar.SetAccent(accent);
        _fallbackArt.SetAccent(accent);
        _vinylDisc.SetAccent(accent);

        if (hasMedia) {
            var title = string.IsNullOrWhiteSpace(active.Title) ? "未知曲目" : active.Title;
            _titleText.Text = title;

            bool showArtist = element.ShowArtist && !string.IsNullOrWhiteSpace(active.Artist);
            _artistText.Text = active.Artist;
            _artistText.IsVisible = showArtist;

            bool showAlbum = element.ShowAlbum && !string.IsNullOrWhiteSpace(active.Album) && element.Layout != NowPlayingLayout.Compact;
            _albumText.Text = active.Album;
            _albumText.IsVisible = showAlbum;

            bool showBadge = element.ShowStatusBadge;
            _statusBadge.IsVisible = showBadge;
            if (showBadge) {
                (_statusText.Text, Color dotColor) = active.State switch {
                    MediaPlaybackState.Playing => ("正在播放", accent),
                    MediaPlaybackState.Paused => ("已暂停", Color.FromArgb(180, 255, 255, 255)),
                    _ => ("已停止", Color.FromArgb(120, 255, 255, 255))
                };
                _statusDotBrush.Color = dotColor;
            }
        } else {
            _titleText.Text = "暂无正在播放的媒体";
            _artistText.Text = "播放音乐或视频后将自动显示";
            _artistText.IsVisible = element.ShowArtist;
            _albumText.IsVisible = false;
            _statusBadge.IsVisible = element.ShowStatusBadge;
            if (element.ShowStatusBadge) {
                _statusText.Text = "空闲";
                _statusDotBrush.Color = Color.FromArgb(110, 255, 255, 255);
            }
        }

        // Cover visibility & corner radius
        bool showCoverArt = element.Layout switch {
            NowPlayingLayout.Vinyl => true, // Vinyl always shows the disc; ShowCover controls album art inside it
            _ => element.ShowCover
        };
        _coverHost.IsVisible = element.Layout != NowPlayingLayout.Vinyl && showCoverArt;
        _vinylDisc.IsVisible = element.Layout == NowPlayingLayout.Vinyl;
        _vinylDisc.SetShowCover(element.ShowCover);

        if (element.Layout == NowPlayingLayout.Compact) {
            double r = Math.Clamp(element.CoverCornerRadius, 0, 20);
            _coverHost.CornerRadius = new CornerRadius(r);
            _coverHost.Width = 40;
            _coverHost.Height = 40;
        } else if (element.Layout == NowPlayingLayout.Card) {
            double r = Math.Clamp(element.CoverCornerRadius, 0, 36);
            _coverHost.CornerRadius = new CornerRadius(r);
            _coverHost.Width = 72;
            _coverHost.Height = 72;
        }

        bool showProgress = hasMedia && element.ShowProgress && active.Duration > TimeSpan.Zero;
        _progressSection.IsVisible = element.Layout != NowPlayingLayout.Compact && showProgress;
        _progressBar.IsVisible = showProgress;
        _compactTimeText.IsVisible = element.Layout == NowPlayingLayout.Compact && showProgress;
        _progressBar.Height = element.Layout == NowPlayingLayout.Compact ? 3 : 4;

        if (showProgress) {
            _lastRenderedSecond = -1;
            UpdateProgress(isPreview ? active.PositionTimestamp : DateTimeOffset.UtcNow);
        }

        UpdateFrameTickSubscription();
        InvalidateMeasure();
        context.InvalidatePresentation();
    }

    void ApplyHostVisibility(ElementContext context, bool hide) {
        if (_hostHidden == hide)
            return;
        _hostHidden = hide;
        context.Host.Opacity = hide ? 0 : 1;
        context.Host.IsHitTestVisible = !hide;
    }

    void RestoreHostVisibility(ElementContext context) {
        if (!_hostHidden)
            return;
        _hostHidden = false;
        context.Host.Opacity = 1;
        context.Host.IsHitTestVisible = true;
    }

    bool UpdateProgress(DateTimeOffset utcNow) {
        if (_element is not { } element)
            return false;
        bool isPreview = _context != null && IsPreviewPurpose(_context.Purpose);
        var active = isPreview ? PreviewSnapshot : _snapshot;
        if (active.Duration <= TimeSpan.Zero)
            return false;

        var pos = isPreview ? active.Position : active.GetInterpolatedPosition(utcNow);
        double ratio = Math.Clamp(pos.TotalSeconds / active.Duration.TotalSeconds, 0, 1);
        bool changed = _progressBar.SetProgress(ratio);

        int sec = (int)pos.TotalSeconds;
        if (sec != _lastRenderedSecond) {
            _lastRenderedSecond = sec;
            changed = true;
            var posStr = FormatDuration(pos);
            var durStr = FormatDuration(active.Duration);
            if (element.Layout == NowPlayingLayout.Compact) {
                _compactTimeText.Text = $"{posStr} / {durStr}";
            } else {
                _elapsedText.Text = posStr;
                _durationText.Text = durStr;
            }
        }
        return changed;
    }

    static string FormatDuration(TimeSpan time) {
        if (time < TimeSpan.Zero)
            time = TimeSpan.Zero;
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes:00}:{time.Seconds:00}";
    }

    void EnsureLayout(NowPlayingLayout layout) {
        if (_builtLayout == layout)
            return;
        _builtLayout = layout;

        _root.Children.Clear();
        _root.ColumnDefinitions.Clear();
        _headerRow.Children.Clear();
        _infoStack.Children.Clear();
        _compactRight.Children.Clear();
        _progressSection.Children.Remove(_progressBar);

        if (layout == NowPlayingLayout.Compact) {
            _root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            _root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            _root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            _root.ColumnSpacing = 12;

            _infoStack.Spacing = 2;
            _infoStack.Children.Add(_titleText);
            _infoStack.Children.Add(_artistText);
            _progressBar.Margin = new Thickness(0, 4, 0, 0);
            _infoStack.Children.Add(_progressBar);

            _compactRight.Children.Add(_compactTimeText);
            _compactRight.Children.Add(_statusBadge);

            _root.Children.Add(_coverHost);
            _root.Children.Add(_infoStack);
            _root.Children.Add(_compactRight);
            Avalonia.Controls.Grid.SetColumn(_coverHost, 0);
            Avalonia.Controls.Grid.SetColumn(_infoStack, 1);
            Avalonia.Controls.Grid.SetColumn(_compactRight, 2);
            return;
        }

        // Card & Vinyl share the right-side info hierarchy
        _root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        _root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        _root.ColumnSpacing = layout == NowPlayingLayout.Vinyl ? 16 : 14;

        _headerRow.Children.Add(_titleText);
        _headerRow.Children.Add(_statusBadge);
        Avalonia.Controls.Grid.SetColumn(_titleText, 0);
        Avalonia.Controls.Grid.SetColumn(_statusBadge, 1);

        _progressBar.Margin = default;
        _progressSection.Children.Insert(0, _progressBar);

        _infoStack.Spacing = 3;
        _infoStack.Children.Add(_headerRow);
        _infoStack.Children.Add(_artistText);
        _infoStack.Children.Add(_albumText);
        _infoStack.Children.Add(_progressSection);

        Control mediaVisual = layout == NowPlayingLayout.Vinyl ? _vinylDisc : _coverHost;
        _root.Children.Add(mediaVisual);
        _root.Children.Add(_infoStack);
        Avalonia.Controls.Grid.SetColumn(mediaVisual, 0);
        Avalonia.Controls.Grid.SetColumn(_infoStack, 1);
    }

    void UpdateCoverImage(MediaSessionSnapshot snapshot, bool isPreview) {
        if (isPreview) {
            if (_loadedCoverRevision != -2) {
                CancelCoverDecode();
                DisposeCoverBitmap();
                _loadedCoverRevision = -2;
                ApplyCoverBitmap(null);
            }
            return;
        }

        if (snapshot.CoverRevision == _loadedCoverRevision)
            return;

        _loadedCoverRevision = snapshot.CoverRevision;
        CancelCoverDecode();

        var bytes = snapshot.CoverBytes;
        if (bytes == null || bytes.Length == 0) {
            DisposeCoverBitmap();
            ApplyCoverBitmap(null);
            return;
        }

        int revision = snapshot.CoverRevision;
        var cts = new CancellationTokenSource();
        _coverDecodeCts = cts;
        var token = cts.Token;

        _ = Task.Run(() => {
            token.ThrowIfCancellationRequested();
            using var ms = new MemoryStream(bytes, writable: false);
            return Bitmap.DecodeToWidth(ms, 256);
        }, token).ContinueWith(task => {
            if (token.IsCancellationRequested || task.IsFaulted || task.IsCanceled) {
                if (task.IsCompletedSuccessfully)
                    task.Result.Dispose();
                return;
            }
            var bmp = task.Result;
            Dispatcher.UIThread.Post(() => {
                if (token.IsCancellationRequested || _element == null || _loadedCoverRevision != revision) {
                    bmp.Dispose();
                    return;
                }
                DisposeCoverBitmap();
                _coverBitmap = bmp;
                ApplyCoverBitmap(bmp);
                _context?.InvalidatePresentation();
            }, DispatcherPriority.Background);
        }, TaskScheduler.Default);
    }

    void ApplyCoverBitmap(Bitmap? bitmap) {
        _coverImage.Source = bitmap;
        _coverImage.IsVisible = bitmap != null;
        _fallbackArt.IsVisible = bitmap == null;
        _vinylDisc.SetCover(bitmap);
    }

    void CancelCoverDecode() {
        _coverDecodeCts?.Cancel();
        _coverDecodeCts?.Dispose();
        _coverDecodeCts = null;
    }

    void DisposeCoverBitmap() {
        _coverImage.Source = null;
        _vinylDisc.SetCover(null);
        _coverBitmap?.Dispose();
        _coverBitmap = null;
    }

    protected override Size MeasureOverride(Size availableSize) {
        if (double.IsInfinity(availableSize.Width)) {
            double preferredWidth = _element?.Layout == NowPlayingLayout.Compact
                ? DefaultCompactWidth
                : DefaultCardWidth;
            return base.MeasureOverride(new Size(preferredWidth, availableSize.Height));
        }
        return base.MeasureOverride(availableSize);
    }

    sealed class RoundedProgressControl : Control {
        static readonly IBrush TrackBrush = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255));
        double _ratio;
        Color _accent = DefaultAccentColor;
        IBrush _fillBrush = new SolidColorBrush(DefaultAccentColor);

        public bool SetProgress(double ratio) {
            double clamped = Math.Clamp(ratio, 0, 1);
            if (Math.Abs(_ratio - clamped) < 0.0005)
                return false;
            _ratio = clamped;
            InvalidateVisual();
            return true;
        }

        public void SetAccent(Color accent) {
            if (_accent == accent)
                return;
            _accent = accent;
            _fillBrush = new SolidColorBrush(accent);
            InvalidateVisual();
        }

        public override void Render(DrawingContext context) {
            var w = Bounds.Width;
            var h = Bounds.Height;
            if (w <= 0 || h <= 0)
                return;

            double radius = h / 2.0;
            context.DrawRectangle(TrackBrush, null, new RoundedRect(new Rect(0, 0, w, h), radius));

            double fillWidth = w * _ratio;
            if (fillWidth > 0.5) {
                fillWidth = Math.Max(fillWidth, Math.Min(w, h));
                context.DrawRectangle(_fillBrush, null, new RoundedRect(new Rect(0, 0, fillWidth, h), radius));
            }
        }
    }

    sealed class FallbackArt : Border {
        readonly FluentIcon _icon = new() {
            Icon = Icon.MusicNote2,
            FontSize = 20,
            Foreground = new SolidColorBrush(Color.FromArgb(225, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Color _accent = DefaultAccentColor;

        public FallbackArt() {
            Child = _icon;
            UpdateBrush();
        }

        public void SetAccent(Color accent) {
            if (_accent == accent)
                return;
            _accent = accent;
            UpdateBrush();
        }

        void UpdateBrush() {
            var c1 = Color.FromArgb(215, (byte)(_accent.R * 0.65), (byte)(_accent.G * 0.65), (byte)(_accent.B * 0.75));
            var c2 = Color.FromArgb(230, (byte)Math.Max(18, _accent.R * 0.25), (byte)Math.Max(20, _accent.G * 0.25), (byte)Math.Max(28, _accent.B * 0.32));
            Background = new LinearGradientBrush {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = {
                    new GradientStop(c1, 0),
                    new GradientStop(c2, 1)
                }
            };
        }
    }

    sealed class VinylDiscView : Control {
        static readonly IBrush DiscBaseBrush = new SolidColorBrush(Color.FromRgb(22, 23, 28));
        static readonly Pen RimPen = new(new SolidColorBrush(Color.FromArgb(55, 255, 255, 255)), 1.0);
        static readonly Pen GroovePen = new(new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)), 0.8);
        static readonly IBrush SpindleHoleBrush = new SolidColorBrush(Color.FromRgb(16, 17, 20));
        static readonly Pen SpindleRingPen = new(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), 1.0);

        Bitmap? _cover;
        bool _showCover = true;
        Color _accent = DefaultAccentColor;
        Pen _sheenPen = CreateSheenPen(DefaultAccentColor);
        IBrush _labelBrush = new SolidColorBrush(Color.FromArgb(230, DefaultAccentColor.R, DefaultAccentColor.G, DefaultAccentColor.B));
        double _angle;

        static Pen CreateSheenPen(Color c) =>
            new(new SolidColorBrush(Color.FromArgb(26, c.R, c.G, c.B)), 2.2);

        public void SetCover(Bitmap? bitmap) {
            if (ReferenceEquals(_cover, bitmap))
                return;
            _cover = bitmap;
            InvalidateVisual();
        }

        public void SetShowCover(bool showCover) {
            if (_showCover == showCover)
                return;
            _showCover = showCover;
            InvalidateVisual();
        }

        public void SetAccent(Color accent) {
            if (_accent == accent)
                return;
            _accent = accent;
            _sheenPen = CreateSheenPen(accent);
            _labelBrush = new SolidColorBrush(Color.FromArgb(230, accent.R, accent.G, accent.B));
            InvalidateVisual();
        }

        public void SetAngle(double angle) {
            if (Math.Abs(_angle - angle) < 0.01)
                return;
            _angle = angle;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context) {
            double size = Math.Min(Bounds.Width, Bounds.Height);
            if (size <= 4)
                return;

            var center = new Point(Bounds.Width / 2.0, Bounds.Height / 2.0);
            double outerRadius = size / 2.0 - 1;
            double labelRadius = outerRadius * 0.52;

            using var rotate = context.PushTransform(
                Matrix.CreateTranslation(-center.X, -center.Y) *
                Matrix.CreateRotation(_angle * Math.PI / 180.0) *
                Matrix.CreateTranslation(center.X, center.Y));

            // Vinyl disc body & subtle grooves
            context.DrawEllipse(DiscBaseBrush, RimPen, center, outerRadius, outerRadius);
            for (double factor = 0.64; factor <= 0.90; factor += 0.09) {
                double r = outerRadius * factor;
                context.DrawEllipse(null, GroovePen, center, r, r);
            }

            // Subtle vinyl specular sheen
            context.DrawEllipse(null, _sheenPen, center, outerRadius * 0.78, outerRadius * 0.78);

            // Center album art or colored label
            var labelRect = new Rect(center.X - labelRadius, center.Y - labelRadius, labelRadius * 2, labelRadius * 2);
            var labelClip = new EllipseGeometry(labelRect);
            using (context.PushGeometryClip(labelClip)) {
                if (_showCover && _cover is { Size: { Width: > 0, Height: > 0 } bmpSize }) {
                    double scale = Math.Max(labelRect.Width / bmpSize.Width, labelRect.Height / bmpSize.Height);
                    double drawW = bmpSize.Width * scale;
                    double drawH = bmpSize.Height * scale;
                    var dest = new Rect(center.X - drawW / 2.0, center.Y - drawH / 2.0, drawW, drawH);
                    context.DrawImage(_cover, dest);
                } else {
                    context.DrawEllipse(_labelBrush, null, center, labelRadius, labelRadius);
                }
            }
            context.DrawEllipse(null, RimPen, center, labelRadius, labelRadius);

            // Center spindle hole
            double holeRadius = Math.Max(3.2, outerRadius * 0.11);
            context.DrawEllipse(SpindleHoleBrush, SpindleRingPen, center, holeRadius, holeRadius);
        }
    }
}
