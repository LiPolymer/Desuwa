using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

/// <summary>Mount a private copy once, so scrubbing never remounts the desktop or enters its history.</summary>
internal sealed class ParameterPreview : Decorator, IDisposable {
    readonly SceneSurface _author;
    readonly SceneDocument _copy;
    readonly Dictionary<Guid, ExposedParameter> _parameters;
    readonly Decorator _contentHost = new();
    readonly Border _loadingOverlay;
    readonly TextBlock _loadingText;
    CancellationTokenSource? _loading;
    GalleryPreview? _preview;
    bool _disposed;

    internal ParameterPreview(SceneSurface surface) {
        _author = surface;
        var serializer = new SceneSerializer(surface.Registry);
        _copy = serializer.Deserialize(serializer.Serialize(surface.Document));
        _parameters = ParameterCatalog.Resolve(_copy, surface.Registry).ToDictionary(p => p.Id);

        _loadingText = new TextBlock {
            Text = "正在生成预览…",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        _loadingText.Bind(TextBlock.ForegroundProperty, _loadingText.GetResourceObservable("TextFillColorSecondaryBrush"));

        var ring = new FAProgressRing {
            IsIndeterminate = true,
            IsActive = true,
            Width = 18,
            Height = 18,
            VerticalAlignment = VerticalAlignment.Center
        };

        var pill = new Border {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            Child = new StackPanel {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { ring, _loadingText }
            }
        };
        pill.Bind(Border.BackgroundProperty, pill.GetResourceObservable("SolidBackgroundFillColorBaseBrush"));
        pill.Bind(Border.BorderBrushProperty, pill.GetResourceObservable("CardStrokeColorDefaultBrush"));

        _loadingOverlay = new Border {
            IsVisible = false,
            IsHitTestVisible = false,
            Child = pill
        };
        _loadingOverlay.Bind(Border.BackgroundProperty, _loadingOverlay.GetResourceObservable("SubtleFillColorSecondaryBrush"));

        var root = new Border {
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            BorderThickness = new Thickness(1),
            Child = new Panel { Children = { _contentHost, _loadingOverlay } }
        };
        root.Bind(Border.BackgroundProperty, root.GetResourceObservable("SubtleFillColorTertiaryBrush"));
        root.Bind(Border.BorderBrushProperty, root.GetResourceObservable("CardStrokeColorDefaultBrush"));
        Child = root;

        _ = LoadAsync();
    }

    async Task LoadAsync() {
        _loading?.Cancel();
        if (_disposed) return;
        using var loading = _loading = new CancellationTokenSource();
        _loadingText.Text = _preview == null ? "正在生成预览…" : "正在刷新预览…";
        _loadingOverlay.IsVisible = true;
        try {
            var preview = await GalleryPreview.CreateAsync(_copy, _author.Registry, _author.Services, ScenePurpose.Preview, loading.Token);
            if (loading.IsCancellationRequested || _disposed) { preview.Dispose(); return; }
            if (_author.Bounds is { Width: > 0, Height: > 0 } bounds) {
                preview.Surface.Width = bounds.Width;
                preview.Surface.Height = bounds.Height;
            }
            var previous = _preview;
            _preview = preview;
            _contentHost.Child = preview.View;
            previous?.Dispose();
        } catch (OperationCanceledException) when (loading.IsCancellationRequested) {
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException) {
            if (!loading.IsCancellationRequested && !_disposed) {
                var previous = _preview;
                _preview = null;
                _contentHost.Child = new TextBlock {
                    Text = $"无法预览：{ex.Message}",
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(12),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                previous?.Dispose();
            }
        } finally {
            if (_loading == loading) {
                _loading = null;
                _loadingOverlay.IsVisible = false;
            }
        }
    }

    internal void Set(Guid id, ParameterValue value) {
        if (!_parameters.TryGetValue(id, out var parameter)) return;
        parameter.SetDefault(value);
        // Gallery still frames resolve file references at mount, unlike live value bindings.
        if (parameter.Source.Field is ModelField<FileReference?>) _ = LoadAsync();
    }

    internal void Reset(Guid id) {
        if (_parameters.TryGetValue(id, out var parameter))
            Set(id, parameter.DefaultValue);
    }

    void Unmount() {
        _loading?.Cancel();
        _loading = null;
        _loadingOverlay.IsVisible = false;
        _contentHost.Child = null;
        _preview?.Dispose();
        _preview = null;
    }

    public void Dispose() {
        _disposed = true;
        Unmount();
    }
}
