using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Sources.Files;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Elements.Shortcut;

public sealed class ShortcutView : Border, IElementView<ShortcutElement> {
    static readonly IBrush HoverFill = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
    static readonly IBrush PressedFill = new SolidColorBrush(Color.FromArgb(68, 255, 255, 255));
    static Cursor HandCursor => field ??= new Cursor(StandardCursorType.Hand);

    readonly Avalonia.Controls.Image _iconImage = new() { Stretch = Stretch.Uniform, IsVisible = false };
    readonly FluentIcon _fallbackIcon = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Avalonia.Controls.Grid _iconSlot = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _label = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    readonly StackPanel _panel = new() { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    ShortcutElement? _element;
    FileIcons? _icons;
    FileIcons.Request? _request;
    IDisposable? _foregroundBinding;
    IDisposable? _textStyle;
    bool _preview;
    bool _pressed;

    public ShortcutView() {
        Background = Brushes.Transparent;
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(8, 6);
        _iconSlot.Children.Add(_iconImage);
        _iconSlot.Children.Add(_fallbackIcon);
        _panel.Children.Add(_iconSlot);
        _panel.Children.Add(_label);
        Child = _panel;
    }

    public void Mount(ShortcutElement element, ElementContext context) {
        _element = element;
        _preview = context.Purpose == ScenePurpose.Preview;
        if (!_preview)
            _icons = context.Services.Get<FileIcons>();
        _foregroundBinding = this.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("TextFillColorPrimaryBrush"));
        _textStyle = TextStyle.Bind(_label, defaultFontSize: 12.5);
        element.PropertyChanged += OnChanged;
        Apply(element, reloadIcon: true);
    }

    public void Unmount() {
        if (_element is not null)
            _element.PropertyChanged -= OnChanged;
        _element = null;
        ReleaseIcon();
        _icons = null;
        _textStyle?.Dispose();
        _foregroundBinding?.Dispose();
        _textStyle = null;
        _foregroundBinding = null;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        if (!_preview && _element is not null)
            LoadIcon(_element);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        ReleaseIcon();
        base.OnDetachedFromVisualTree(e);
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (_element is null)
            return;
        var reload = e.PropertyName is nameof(ShortcutElement.Target) or nameof(ShortcutElement.IconSize);
        Apply(_element, reload);
    }

    void Apply(ShortcutElement shortcut, bool reloadIcon) {
        var size = shortcut.IconSize;
        _iconSlot.Width = size;
        _iconSlot.Height = size;
        _iconImage.Width = size;
        _iconImage.Height = size;
        _fallbackIcon.FontSize = Math.Max(14, Math.Round(size * 0.72));

        _panel.Orientation = shortcut.Layout == ShortcutLayout.Horizontal ? Orientation.Horizontal : Orientation.Vertical;
        _label.IsVisible = shortcut.Layout != ShortcutLayout.IconOnly;
        _label.Text = _preview && string.IsNullOrWhiteSpace(shortcut.Label) ? "快捷方式" : shortcut.ResolveLabel();
        if (shortcut.Layout == ShortcutLayout.Vertical) {
            _label.TextAlignment = TextAlignment.Center;
            _label.HorizontalAlignment = HorizontalAlignment.Center;
            _label.TextWrapping = TextWrapping.Wrap;
            _label.MaxLines = 2;
            _label.MaxWidth = Math.Max(72, size + 44);
        } else {
            _label.TextAlignment = TextAlignment.Left;
            _label.HorizontalAlignment = HorizontalAlignment.Left;
            _label.VerticalAlignment = VerticalAlignment.Center;
            _label.TextWrapping = TextWrapping.NoWrap;
            _label.MaxLines = 1;
            _label.MaxWidth = 240;
        }

        if (_preview) {
            ShowFallback(ShortcutElement.IsWebUrl(shortcut.Target) ? Icon.Globe : Icon.Link);
            return;
        }
        var target = shortcut.Target.Trim();
        Cursor = string.IsNullOrEmpty(target) ? Cursor.Default : HandCursor;
        ToolTip.SetTip(this, string.IsNullOrEmpty(target) ? null : target);

        if (reloadIcon)
            LoadIcon(shortcut);
    }

    void LoadIcon(ShortcutElement shortcut) {
        ReleaseIcon();
        var target = shortcut.Target.Trim();
        if (string.IsNullOrEmpty(target)) {
            ShowFallback(Icon.Link);
            return;
        }
        if (ShortcutElement.IsWebUrl(target)) {
            ShowFallback(Icon.Globe);
            return;
        }
        if (VisualRoot == null || _icons == null) {
            ShowFallback(Directory.Exists(target) ? Icon.Folder : Icon.Document);
            return;
        }

        try {
            bool isDir = Directory.Exists(target);
            bool isFile = !isDir && File.Exists(target);
            if (!isDir && !isFile) {
                ShowFallback(Icon.Link);
                return;
            }
            var info = isDir ? (FileSystemInfo)new DirectoryInfo(target) : new FileInfo(target);
            var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var pixels = Math.Clamp((int)Math.Ceiling(shortcut.IconSize * scale), 16, 256);
            var key = new FileIcons.Key(info.FullName, info.LastWriteTimeUtc,
                info is FileInfo file ? file.Length : 0, pixels, IconOnly: true, IsDirectory: isDir);
            _request = _icons.Acquire(key, OnIconReady);
            if (_request.Complete)
                OnIconReady();
            else
                ShowFallback(isDir ? Icon.Folder : Icon.Document);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            ShowFallback(Icon.Link);
        }
    }

    void OnIconReady() {
        if (_request?.Image is { } bitmap) {
            _iconImage.Source = bitmap;
            _iconImage.IsVisible = true;
            _fallbackIcon.IsVisible = false;
        }
    }

    void ShowFallback(Icon symbol) {
        _iconImage.Source = null;
        _iconImage.IsVisible = false;
        _fallbackIcon.Icon = symbol;
        _fallbackIcon.IsVisible = true;
    }

    void ReleaseIcon() {
        _iconImage.Source = null;
        if (_request is not null && _icons is not null)
            _icons.Release(_request, OnIconReady);
        _request = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == IsPointerOverProperty)
            UpdateVisualState();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e) {
        base.OnPointerPressed(e);
        if (_preview || _element is null || string.IsNullOrWhiteSpace(_element.Target) ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        _pressed = true;
        UpdateVisualState();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        if (!_pressed || e.InitialPressMouseButton != MouseButton.Left)
            return;
        _pressed = false;
        UpdateVisualState();
        var inside = new Rect(Bounds.Size).Contains(e.GetPosition(this));
        if (inside && _element is { } element)
            Launch(element.Target.Trim());
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) {
        base.OnPointerCaptureLost(e);
        _pressed = false;
        UpdateVisualState();
    }

    void UpdateVisualState() {
        if (_element is null || string.IsNullOrWhiteSpace(_element.Target)) {
            Background = Brushes.Transparent;
            return;
        }
        Background = _pressed ? PressedFill : IsPointerOver ? HoverFill : Brushes.Transparent;
    }

    static void Launch(string target) {
        if (string.IsNullOrEmpty(target) || !OperatingSystem.IsWindows())
            return;
        if (!ShortcutElement.IsWebUrl(target) && !File.Exists(target) && !Directory.Exists(target))
            return;
        try {
            ShellFiles.Open(target);
        } catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException) {
            // Keep the desktop host resilient if a target moved or failed to start.
        }
    }
}
