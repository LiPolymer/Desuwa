using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Desuwa.Framework.Editing;
using Desuwa.Services;

namespace Desuwa.Editor;

public partial class WallpaperMetadataWindow : Window {
    readonly CancellationTokenSource _lifetime = new();
    byte[]? _pending;
    bool _restore;

    public WallpaperMetadataWindow() => InitializeComponent();

    internal void ShowFor(EditorWorkspace workspace, Window owner, SceneLibrary library, string id) {
        var preset = library.GetPreset(id);
        WallpaperName.Text = preset.Name;
        Author.Text = preset.Author;
        Description.Text = preset.Description;
        Dismiss.Click += (_, _) => Close();
        Cancel.Click += (_, _) => Close();
        KeyDown += (_, e) => {
            if (!e.Handled && e.Key == Key.Escape) {
                e.Handled = true;
                Close();
            }
        };
        Closed += (_, _) => {
            _lifetime.Cancel();
            _lifetime.Dispose();
            Preview(null);
        };
        Capture.Click += (_, _) => {
            try {
                Stage(SceneCoverService.Capture(workspace.ActiveLayer.Surface));
            } catch (Exception ex) {
                Status.Text = $"截取失败：{ex.Message}";
            }
        };
        Choose.Click += async (_, _) => await ChangeCoverAsync(ChooseImageAsync);
        Restore.Click += async (_, _) => await ChangeCoverAsync(async token => {
            var automatic = await library.Covers.LoadAsync(id, token, automaticOnly: true);
            if (token.IsCancellationRequested) {
                automatic?.Dispose();
                return;
            }
            Preview(automatic);
            _pending = null;
            _restore = true;
            Status.Text = automatic == null ? "保存并退出编辑后将自动生成封面" : "保存后将恢复自动封面";
        });
        Save.Click += (_, _) => {
            if (string.IsNullOrWhiteSpace(WallpaperName.Text)) {
                WallpaperName.Focus();
                Status.Text = "壁纸名称不能为空。";
                return;
            }
            try {
                library.UpdateMetadata(id, WallpaperName.Text, Author.Text, Description.Text);
                if (_restore) library.Covers.RestoreAutomatic(id);
                else if (_pending != null) library.Covers.Save(id, _pending, pinned: true);
                Close();
            } catch (Exception ex) when (SceneCoverService.ImageError(ex) || ex is JsonException) {
                Status.Text = $"保存失败：{ex.Message}";
            }
        };
        this.ShowBeside(owner);
        _ = ChangeCoverAsync(async token => {
            var cover = await library.Covers.LoadAsync(id, token);
            if (token.IsCancellationRequested) cover?.Dispose();
            else Preview(cover);
        });
    }

    async Task ChangeCoverAsync(Func<CancellationToken, Task> action) {
        CoverActions.IsEnabled = Save.IsEnabled = false;
        try {
            await action(_lifetime.Token);
        } catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) {
        } catch (Exception ex) when (SceneCoverService.ImageError(ex)) {
            Status.Text = $"无法读取封面：{ex.Message}";
        } finally {
            CoverActions.IsEnabled = Save.IsEnabled = true;
        }
    }

    async Task ChooseImageAsync(CancellationToken token) {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = "选择封面图片", FileTypeFilter = [FilePickerFileTypes.ImageAll]
        });
        using var file = files.FirstOrDefault();
        if (file == null || token.IsCancellationRequested) return;
        await using var stream = await file.OpenReadAsync();
        var png = await Task.Run(() => {
            using var image = new Bitmap(stream);
            return SceneCoverService.Encode(image);
        }, token);
        if (!token.IsCancellationRequested) Stage(png);
    }

    void Stage(byte[] png) {
        using var input = new MemoryStream(png, writable: false);
        Preview(new Bitmap(input));
        _pending = png;
        _restore = false;
        Status.Text = "保存后将固定此封面";
    }

    void Preview(Bitmap? next) {
        var old = Cover.Source as Bitmap;
        Cover.Source = next;
        Placeholder.IsVisible = next == null;
        old?.Dispose();
    }

    void OnDrag(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    void OnResize(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginResizeDrag(WindowEdge.SouthEast, e);
    }
}
