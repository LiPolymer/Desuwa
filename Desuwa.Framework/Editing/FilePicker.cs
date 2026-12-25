using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Editing;

public sealed class FilePicker : UserControl {
    public static readonly StyledProperty<FileReference?> ValueProperty = AvaloniaProperty.Register<FilePicker, FileReference?>(
        nameof(Value), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<bool> IsMixedProperty = AvaloniaProperty.Register<FilePicker, bool>(
        nameof(IsMixed), false);

    readonly TextBlock _name = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold };
    readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _notice = new() { IsVisible = false, TextWrapping = TextWrapping.Wrap };
    readonly MenuItem _local = new();
    readonly MenuItem _copy = new() { Header = "复制到素材库" };
    readonly MenuItem _clear = new() { Header = "清除引用" };
    readonly SplitButton _button;
    readonly Button _cancel = new() { Content = "取消", IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    IServiceProvider _services = null!;
    FileSlotType _type = null!;
    CancellationToken _lifetime;
    CancellationTokenSource? _pending;
    int _revision;

    public FilePicker() {
        _button = new SplitButton {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Spacing = 2, Children = { _name, _status } },
            Flyout = new MenuFlyout { ItemsSource = new[] { _local, _copy, _clear } }, IsEnabled = false
        };
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        Grid.SetColumn(_cancel, 1);
        Content = new StackPanel {
            Spacing = 6,
            Children = {
                new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, Children = { _button, _cancel } },
                _notice
            }
        };
        _button.Click += (_, _) => Browse(local: false);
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
        DragDrop.AddDropHandler(this, OnDrag);
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => Cancel();
    }

    public FileReference? Value {
        get => GetValue(ValueProperty);
        set => SetCurrentValue(ValueProperty, value);
    }

    public bool IsMixed {
        get => GetValue(IsMixedProperty);
        set => SetCurrentValue(IsMixedProperty, value);
    }

    public event Action<FileReference?>? ValueChanged;

    public void Bind(IServiceProvider services, FileSlotType type, CancellationToken lifetime) {
        _services = services;
        _type = type;
        _lifetime = lifetime;
        _local.Header = type.IsDirectory ? "浏览本地文件夹…" : "浏览本地文件…";
        AutomationProperties.SetName(_button, $"选择{type.Name}");
        Refresh();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty || change.Property == IsMixedProperty)
            Refresh();
    }

    void Commit(FileReference? source) {
        if (_lifetime.IsCancellationRequested || !IsEffectivelyVisible)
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
        var revision = ++_revision;
        if (!IsLoaded || _type == null || _lifetime.IsCancellationRequested)
            return;
        if (IsMixed) {
            _button.IsEnabled = true;
            _clear.IsEnabled = true;
            _copy.IsVisible = false;
            _name.Text = "— 混合值 —";
            _status.Text = _type.IsDirectory ? "选择文件夹以统一覆盖" : "选择文件以统一覆盖";
            ToolTip.SetTip(_button, "多个选中项引用了不同素材");
            return;
        }
        var source = Value;
        var path = source.Resolve(_services);
        _button.IsEnabled = true;
        _clear.IsEnabled = source != null;
        _copy.IsVisible = source is FileReference.External && Picker(_services) != null;
        var name = source.DisplayName(_services);
        _name.Text = source == null ? $"选择{_type.Name}" : string.IsNullOrEmpty(name) ? path : name;
        ToolTip.SetTip(_button, path ?? _name.Text);
        if (source == null) {
            _status.Text = _type.IsDirectory ? "或拖放文件夹到此处" : "或拖放文件到此处";
            return;
        }
        var origin = source is FileReference.Managed ? "素材库" : "外部引用";
        _status.Text = origin;
        var type = _type;
        var lifetime = _lifetime;
        try {
            if ((path == null || !await Task.Run(() => type.Exists(path), lifetime)) &&
                revision == _revision && !lifetime.IsCancellationRequested && IsLoaded)
                _status.Text = $"{origin} · 素材缺失，点击重新选择";
        } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    void Browse(bool local) {
        if (TopLevel.GetTopLevel(this) is { } owner)
            Start("正在选择并检查素材…", async token => local
                ? await PickLocalAsync(owner, _type, token) : await PickAsync(owner, _services, _type, token));
    }

    void OnDrag(object? sender, DragEventArgs e) {
        e.Handled = true;
        var copy = e.DragEffects & DragDropEffects.Copy;
        e.DragEffects = DragDropEffects.None;
        if (!_button.IsEnabled || _lifetime.IsCancellationRequested || copy == DragDropEffects.None)
            return;
        if (AssetDrag.Read(e.DataTransfer) is { } asset) {
            if (asset.Resolve(_services) is not { } resolved || !_type.Accepts(resolved))
                return;
            if (e.RoutedEvent == DragDrop.DropEvent) {
                if (!_type.Exists(resolved)) {
                    Notice($"素材缺失或不包含可用的{_type.Name}。");
                    return;
                }
                Commit(asset);
            }
            e.DragEffects = copy;
            return;
        }
        if (!e.DataTransfer.Contains(DataFormat.File))
            return;
        e.DragEffects = copy;
        if (e.RoutedEvent != DragDrop.DropEvent)
            return;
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
        _button.IsEnabled = _type != null && !_lifetime.IsCancellationRequested;
        Notice(null);
    }

    async void Start(string progress, Func<CancellationToken, Task<FileReference?>> action) {
        if (_pending != null || _lifetime.IsCancellationRequested)
            return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _pending = request;
        _button.IsEnabled = false;
        _cancel.IsVisible = true;
        Notice(progress);
        FileReference? result;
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
                _button.IsEnabled = !_lifetime.IsCancellationRequested;
                Notice(request.IsCancellationRequested ? null : error);
            }
        }
        if (result != null && !request.IsCancellationRequested)
            Commit(result);
    }

    static IFilePickerService? Picker(IServiceProvider services) =>
        services.Get<IFilePickerService>();

    public static async Task<FileReference?> PickAsync(TopLevel owner, IServiceProvider services, FileSlotType type, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        return Picker(services) is { } picker ? await picker.PickAsync(owner, type, token) : await PickLocalAsync(owner, type, token);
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
