using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Desuwa.Services;

namespace Desuwa.Editor;

/// <summary>Mount a private copy once, so scrubbing never remounts the desktop or enters its history.</summary>
internal sealed class ParameterPreview : Decorator, IDisposable {
    readonly SceneSurface _author;
    readonly SceneDocument _copy;
    readonly Dictionary<Guid, ExposedParameter> _parameters;
    CancellationTokenSource? _loading;
    GalleryPreview? _preview;

    internal ParameterPreview(SceneSurface surface) {
        _author = surface;
        var serializer = new SceneSerializer(surface.Registry);
        _copy = serializer.Deserialize(serializer.Serialize(surface.Document));
        _parameters = ParameterCatalog.Resolve(_copy, surface.Registry).ToDictionary(p => p.Id);
        _ = LoadAsync();
    }

    async Task LoadAsync() {
        Unmount();
        using var loading = _loading = new CancellationTokenSource();
        try {
            var preview = await GalleryPreview.CreateAsync(_copy, _author.Registry, _author.Services, ScenePurpose.Preview, loading.Token);
            if (loading.IsCancellationRequested) { preview.Dispose(); return; }
            _preview = preview;
            if (_author.Bounds is { Width: > 0, Height: > 0 } bounds) {
                preview.Surface.Width = bounds.Width;
                preview.Surface.Height = bounds.Height;
            }
            Child = preview.View;
        } catch (OperationCanceledException) when (loading.IsCancellationRequested) {
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException) {
            if (!loading.IsCancellationRequested) Child = new TextBlock { Text = $"无法预览：{ex.Message}", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        } finally {
            if (_loading == loading) _loading = null;
        }
    }

    internal void Set(Guid id, DriverValue value) {
        var parameter = _parameters[id];
        parameter.SetDefault(value);
        // Gallery still frames resolve file references at mount, unlike live value bindings.
        if (parameter.Source.Field is ModelField<FileReference?>) _ = LoadAsync();
    }

    internal void Reset(Guid id) => Set(id, _parameters[id].DefaultValue);

    void Unmount() {
        _loading?.Cancel();
        Child = null;
        _preview?.Dispose();
        _preview = null;
    }

    public void Dispose() => Unmount();
}
