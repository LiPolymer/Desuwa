using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Editing;

public sealed class FilePicker : UserControl {
    public static readonly StyledProperty<ResourceReference?> ValueProperty = AvaloniaProperty.Register<FilePicker, ResourceReference?>(
        nameof(Value), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<bool> IsMixedProperty = AvaloniaProperty.Register<FilePicker, bool>(
        nameof(IsMixed), false);

    // Compact 16x16 Fluent-style path geometries for media slot fallbacks & chevron.
    static readonly StreamGeometry ImageGlyph = StreamGeometry.Parse("M2 4.5A2.5 2.5 0 0 1 4.5 2h7A2.5 2.5 0 0 1 14 4.5v7a2.5 2.5 0 0 1-2.5 2.5h-7A2.5 2.5 0 0 1 2 11.5v-7ZM4.5 3.5a1 1 0 0 0-1 1v5.09l2.22-2.22a1.25 1.25 0 0 1 1.77 0L10.62 10.5H11.5a1 1 0 0 0 1-1v-5a1 1 0 0 0-1-1h-7ZM10 6.75a1.25 1.25 0 1 0 0-2.5 1.25 1.25 0 0 0 0 2.5Z");
    static readonly StreamGeometry VideoGlyph = StreamGeometry.Parse("M2 4.5A2.5 2.5 0 0 1 4.5 2h7A2.5 2.5 0 0 1 14 4.5v7a2.5 2.5 0 0 1-2.5 2.5h-7A2.5 2.5 0 0 1 2 11.5v-7Zm4.5 1.15v4.7a.65.65 0 0 0 1 .55l3.7-2.35a.65.65 0 0 0 0-1.1L7.5 5.1a.65.65 0 0 0-1 .55Z");
    static readonly StreamGeometry FolderGlyph = StreamGeometry.Parse("M2 4.5A2.5 2.5 0 0 1 4.5 2h2.17c.53 0 1.04.21 1.42.59L9 3.5h2.5A2.5 2.5 0 0 1 14 6v5.5a2.5 2.5 0 0 1-2.5 2.5h-7A2.5 2.5 0 0 1 2 11.5v-7Z");
    static readonly StreamGeometry WarningGlyph = StreamGeometry.Parse("M8.87 2.52a1 1 0 0 0-1.74 0L1.64 12.5A1 1 0 0 0 2.5 14h11a1 1 0 0 0 .87-1.5L8.87 2.52ZM8 5.5a.75.75 0 0 1 .75.75v3a.75.75 0 0 1-1.5 0v-3A.75.75 0 0 1 8 5.5Zm0 6.5a.85.85 0 1 1 0-1.7.85.85 0 0 1 0 1.7Z");
    static readonly StreamGeometry ChevronDownGlyph = StreamGeometry.Parse("M3.22 5.72a.75.75 0 0 1 1.06 0L8 9.44l3.72-3.72a.75.75 0 1 1 1.06 1.06l-4.25 4.25a.75.75 0 0 1-1.06 0L3.22 6.78a.75.75 0 0 1 0-1.06Z");

    readonly Border _shell;
    readonly Border _thumbFrame;
    readonly Image _thumbnail = new() { Stretch = Stretch.UniformToFill, IsVisible = false };
    readonly PathIcon _glyph = new() {
        Width = 14, Height = 14,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly TextBlock _name = new() {
        FontSize = 12.5,
        FontWeight = FontWeight.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    readonly TextBlock _status = new() {
        FontSize = 11,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    readonly TextBlock _notice = new() {
        FontSize = 11.5,
        IsVisible = false,
        TextWrapping = TextWrapping.Wrap
    };
    readonly MenuItem _local = new();
    readonly MenuItem _copy = new() { Header = "复制到素材库" };
    readonly MenuItem _clear = new() { Header = "清除引用" };
    readonly Button _pickButton;
    readonly Button _menuButton;
    readonly Button _cancel = new() { Content = "取消", IsVisible = false, VerticalAlignment = VerticalAlignment.Center };

    IServiceProvider _services = null!;
    FileSlotType _type = null!;
    CancellationToken _lifetime;
    CancellationTokenSource? _pending;
    CancellationTokenSource? _thumbLoad;
    Bitmap? _thumbBitmap;
    int _revision;

    public FilePicker() {
        RenderOptions.SetBitmapInterpolationMode(_thumbnail, BitmapInterpolationMode.HighQuality);

        _thumbFrame = new Border {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Panel { Children = { _glyph, _thumbnail } }
        };
        _thumbFrame.Bind(Border.BackgroundProperty, _thumbFrame.GetResourceObservable("SubtleFillColorSecondaryBrush"));
        _thumbFrame.Bind(Border.BorderBrushProperty, _thumbFrame.GetResourceObservable("ControlStrokeColorDefaultBrush"));

        _status.Bind(TextBlock.ForegroundProperty, _status.GetResourceObservable("TextFillColorSecondaryBrush"));
        _notice.Bind(TextBlock.ForegroundProperty, _notice.GetResourceObservable("TextFillColorSecondaryBrush"));

        var info = new StackPanel {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _name, _status }
        };
        Grid.SetColumn(info, 1);

        _pickButton = new Button {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(3, 0, 0, 3),
            Padding = new Thickness(6, 4),
            MinHeight = 0,
            IsEnabled = false,
            Content = new Grid {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = 8,
                Children = { _thumbFrame, info }
            }
        };

        var divider = new Border {
            Width = 1,
            Margin = new Thickness(0, 6)
        };
        divider.Bind(Border.BackgroundProperty, divider.GetResourceObservable("DividerStrokeColorDefaultBrush"));
        Grid.SetColumn(divider, 1);

        var chevron = new PathIcon {
            Data = ChevronDownGlyph,
            Width = 10,
            Height = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        chevron.Bind(TemplatedControl.ForegroundProperty, chevron.GetResourceObservable("TextFillColorSecondaryBrush"));

        _menuButton = new Button {
            Width = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0, 3, 3, 0),
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = chevron,
            Flyout = new MenuFlyout { ItemsSource = new[] { _local, _copy, _clear } },
            IsEnabled = false
        };
        ToolTip.SetTip(_menuButton, "更多素材操作");
        AutomationProperties.SetName(_menuButton, "更多素材操作");
        Grid.SetColumn(_menuButton, 2);

        _shell = new Border {
            MinHeight = 40,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = new Grid {
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                Children = { _pickButton, divider, _menuButton }
            }
        };
        SetDragHighlight(false);

        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        Grid.SetColumn(_cancel, 1);
        Content = new StackPanel {
            Spacing = 4,
            Children = {
                new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, Children = { _shell, _cancel } },
                _notice
            }
        };

        _pickButton.Click += (_, _) => Browse(local: false);
        _local.Click += (_, _) => Browse(local: true);
        _copy.Click += (_, _) => {
            if (Value is FileReference.External file && Picker(_services) is { } picker)
                Start("正在复制到素材库…", async token => await picker.ImportAsync(file.Path, _type, token));
        };
        _clear.Click += (_, _) => Commit(null);
        _cancel.Click += (_, _) => Cancel();
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragEnterHandler(this, OnDrag);
        DragDrop.AddDragOverHandler(this, OnDrag);
        DragDrop.AddDragLeaveHandler(this, OnDragLeave);
        DragDrop.AddDropHandler(this, OnDrag);
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => {
            Cancel();
            ClearThumbnail();
        };
    }

    public ResourceReference? Value {
        get => GetValue(ValueProperty);
        set => SetCurrentValue(ValueProperty, value);
    }

    public bool IsMixed {
        get => GetValue(IsMixedProperty);
        set => SetCurrentValue(IsMixedProperty, value);
    }

    public event Action<ResourceReference?>? ValueChanged;

    public void Bind(IServiceProvider services, FileSlotType type, CancellationToken lifetime) {
        _services = services;
        _type = type;
        _lifetime = lifetime;
        _local.Header = type.IsDirectory ? "浏览本地文件夹…" : "浏览本地文件…";
        AutomationProperties.SetName(_pickButton, $"选择{type.Name}");
        Refresh();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty || change.Property == IsMixedProperty)
            Refresh();
    }

    void SetButtonsEnabled(bool enabled) {
        _pickButton.IsEnabled = enabled;
        _menuButton.IsEnabled = enabled;
    }

    void SetDragHighlight(bool active) {
        if (active) {
            _shell.Bind(Border.BackgroundProperty, _shell.GetResourceObservable("SubtleFillColorSecondaryBrush"));
            _shell.Bind(Border.BorderBrushProperty, _shell.GetResourceObservable("AccentFillColorDefaultBrush"));
            _shell.BorderThickness = new Thickness(1.5);
        } else {
            _shell.Bind(Border.BackgroundProperty, _shell.GetResourceObservable("ControlFillColorDefaultBrush"));
            _shell.Bind(Border.BorderBrushProperty, _shell.GetResourceObservable("ControlStrokeColorDefaultBrush"));
            _shell.BorderThickness = new Thickness(1);
        }
    }

    void SetGlyph(bool missing) {
        if (missing) {
            _glyph.Data = WarningGlyph;
            _glyph.Bind(TemplatedControl.ForegroundProperty, _glyph.GetResourceObservable("SystemFillColorCautionBrush"));
            _status.Bind(TextBlock.ForegroundProperty, _status.GetResourceObservable("SystemFillColorCautionBrush"));
            return;
        }
        _glyph.Data = _type switch {
            { IsDirectory: true } => FolderGlyph,
            { Name: var n } when n.Contains("视频", StringComparison.Ordinal) => VideoGlyph,
            _ => ImageGlyph
        };
        _glyph.Bind(TemplatedControl.ForegroundProperty, _glyph.GetResourceObservable("TextFillColorSecondaryBrush"));
        _status.Bind(TextBlock.ForegroundProperty, _status.GetResourceObservable("TextFillColorSecondaryBrush"));
    }

    void ClearThumbnail() {
        _thumbLoad?.Cancel();
        _thumbLoad?.Dispose();
        _thumbLoad = null;
        _thumbnail.IsVisible = false;
        _thumbnail.Source = null;
        _glyph.IsVisible = true;
        _thumbBitmap?.Dispose();
        _thumbBitmap = null;
    }

    void Commit(ResourceReference? source) {
        if (_lifetime.IsCancellationRequested)
            return;
        bool wasMixed = IsMixed;
        if (wasMixed) IsMixed = false;
        if (!wasMixed && Value == source) {
            Refresh();
            return;
        }
        Value = source;
        ValueChanged?.Invoke(source);
    }

    async void Refresh() {
        Cancel();
        ClearThumbnail();
        var revision = ++_revision;
        if (!IsLoaded || _type == null || _lifetime.IsCancellationRequested)
            return;
        SetGlyph(missing: false);
        if (IsMixed) {
            SetButtonsEnabled(true);
            _clear.IsEnabled = true;
            _copy.IsVisible = false;
            _name.Text = "— 混合值 —";
            _status.Text = _type.IsDirectory ? "选择文件夹以统一覆盖" : "选择文件以统一覆盖";
            ToolTip.SetTip(_pickButton, "多个选中项引用了不同素材");
            return;
        }
        SetButtonsEnabled(true);
        if (Value is ResourceCollection collection) {
            _clear.IsEnabled = true;
            _copy.IsVisible = false;
            _glyph.Data = FolderGlyph;
            _name.Text = _services.Get<ICollectionPickerService>()?.Describe(collection) ?? "集合";
            _status.Text = $"{_type.Constraint?.CollectionMember?.Name}集合";
            ToolTip.SetTip(_pickButton, _name.Text);
            return;
        }
        var source = Value as FileReference;
        var path = source.Resolve(_services);
        _clear.IsEnabled = source != null;
        _copy.IsVisible = source is FileReference.External && Picker(_services) != null;
        var name = source.DisplayName(_services);
        _name.Text = source == null ? $"选择{_type.Name}" : string.IsNullOrEmpty(name) ? path : name;
        ToolTip.SetTip(_pickButton, path ?? _name.Text);
        if (source == null) {
            _status.Text = _type.IsDirectory ? "点击选择或拖放文件夹" : "点击选择或拖放文件";
            return;
        }
        var origin = source is FileReference.Managed ? "素材库" : "外部引用";
        _status.Text = origin;
        var type = _type;
        var lifetime = _lifetime;
        try {
            bool exists = path != null && await Task.Run(() => type.Exists(path), lifetime);
            if (revision != _revision || lifetime.IsCancellationRequested || !IsLoaded)
                return;
            if (!exists) {
                SetGlyph(missing: true);
                _status.Text = $"{origin} · 素材缺失，点击重新选择";
                return;
            }
            if (Picker(_services) is { } picker && path != null) {
                var thumbCts = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                _thumbLoad = thumbCts;
                var bitmap = await picker.LoadThumbnailAsync(path, type, thumbCts.Token);
                if (revision != _revision || thumbCts.IsCancellationRequested || !IsLoaded) {
                    bitmap?.Dispose();
                    return;
                }
                if (bitmap != null) {
                    _thumbBitmap?.Dispose();
                    _thumbBitmap = bitmap;
                    _thumbnail.Source = bitmap;
                    _thumbnail.IsVisible = true;
                    _glyph.IsVisible = false;
                }
            }
        } catch (OperationCanceledException) when (lifetime.IsCancellationRequested || _thumbLoad?.IsCancellationRequested == true) { }
    }

    void Browse(bool local) {
        if (TopLevel.GetTopLevel(this) is { } owner)
            Start("正在选择并检查素材…", async token => local
                ? await PickLocalAsync(owner, _type, token) : await PickAsync(owner, _services, _type, token, Value as ResourceCollection), showCancel: false);
    }

    void OnDragLeave(object? sender, DragEventArgs e) => SetDragHighlight(false);

    void OnDrag(object? sender, DragEventArgs e) {
        e.Handled = true;
        var copy = e.DragEffects & DragDropEffects.Copy;
        e.DragEffects = DragDropEffects.None;
        if (!IsEffectivelyEnabled || !_pickButton.IsEnabled || _lifetime.IsCancellationRequested || copy == DragDropEffects.None) {
            SetDragHighlight(false);
            return;
        }
        if (AssetDrag.Read(e.DataTransfer) is { } asset) {
            if (asset.Resolve(_services) is not { } resolved || !_type.Accepts(resolved)) {
                SetDragHighlight(false);
                return;
            }
            if (e.RoutedEvent == DragDrop.DropEvent) {
                SetDragHighlight(false);
                if (!_type.Exists(resolved)) {
                    Notice($"素材缺失或不包含可用的{_type.Name}。");
                    return;
                }
                Start("正在检查素材…", async token => {
                    await _type.ValidateAsync(resolved, token);
                    return asset;
                });
            } else {
                SetDragHighlight(true);
            }
            e.DragEffects = copy;
            return;
        }
        if (!e.DataTransfer.Contains(DataFormat.File)) {
            SetDragHighlight(false);
            return;
        }
        e.DragEffects = copy;
        if (e.RoutedEvent != DragDrop.DropEvent) {
            SetDragHighlight(true);
            return;
        }
        SetDragHighlight(false);
        // The transfer is only valid until this event returns.
        if (e.DataTransfer.TryGetFiles() is not [var item] || (item is IStorageFolder) != _type.IsDirectory ||
            item.TryGetLocalPath() is not { } path) {
            e.DragEffects = DragDropEffects.None;
            Notice($"请拖放单个本地{_type.Name}。");
            return;
        }
        Start("正在检查素材…", async token => await ExternalAsync(path, _type, token));
    }

    void Notice(string? message) {
        _notice.Text = message;
        _notice.IsVisible = message != null;
    }

    void Cancel() {
        _pending?.Cancel();
        _pending = null;
        _cancel.IsVisible = false;
        SetButtonsEnabled(_type != null && !_lifetime.IsCancellationRequested);
        Notice(null);
    }

    async void Start(string progress, Func<CancellationToken, Task<ResourceReference?>> action, bool showCancel = true) {
        if (_pending != null || _lifetime.IsCancellationRequested)
            return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _pending = request;
        SetButtonsEnabled(false);
        _cancel.IsVisible = showCancel;
        Notice(progress);
        ResourceReference? result;
        string? error = null;
        try {
            result = await action(request.Token);
        } catch (OperationCanceledException) {
            return;
        } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                     InvalidOperationException or NotSupportedException or ArgumentException) {
            error = ex.Message;
            return;
        } finally {
            if (_pending == request) {
                _pending = null;
                _cancel.IsVisible = false;
                SetButtonsEnabled(!_lifetime.IsCancellationRequested);
                Notice(request.IsCancellationRequested ? null : error);
            }
        }
        if (result != null && !request.IsCancellationRequested)
            Commit(result);
    }

    static IFilePickerService? Picker(IServiceProvider services) =>
        services.Get<IFilePickerService>();

    public static async Task<ResourceReference?> PickAsync(TopLevel owner, IServiceProvider services, FileSlotType type, CancellationToken token, ResourceCollection? current = null) {
        token.ThrowIfCancellationRequested();
        return Picker(services) is { } picker ? await picker.PickAsync(owner, type, token, current) : await PickLocalAsync(owner, type, token);
    }

    public static async Task<FileReference.External?> PickLocalAsync(TopLevel owner, FileSlotType type, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var title = $"选择{type.Name}";
        using IStorageItem? item = type.IsDirectory
            ? (await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title })).FirstOrDefault()
            : (await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                Title = title, FileTypeFilter = [type.Filter], AllowMultiple = false
            })).FirstOrDefault();
        token.ThrowIfCancellationRequested();
        if (item == null)
            return null;
        return await ExternalAsync(item.TryGetLocalPath() ?? throw new IOException("仅支持本地素材。"), type, token);
    }

    static async Task<FileReference.External> ExternalAsync(string path, FileSlotType type, CancellationToken token) {
        if (!type.IsDirectory && !type.Accepts(path))
            throw new InvalidDataException($"请选择支持的{type.Name}。");
        await type.ValidateAsync(path, token);
        token.ThrowIfCancellationRequested();
        return new FileReference.External(path);
    }
}
