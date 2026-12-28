using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.Services;
using Desuwa.ViewModels;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;
using Microsoft.Extensions.Logging;

namespace Desuwa.Views;

/// <summary>
/// Renders a <see cref="PluginIconDescriptor"/> using either a Fluent glyph or a ref-counted cached <see cref="Bitmap"/>
/// that is disposed when no visible icon view references it.
/// </summary>
public sealed class PluginIconView : ContentControl {
    public static readonly StyledProperty<PluginIconDescriptor?> DescriptorProperty =
        AvaloniaProperty.Register<PluginIconView, PluginIconDescriptor?>(nameof(Descriptor));

    public static readonly StyledProperty<double> GlyphSizeProperty =
        AvaloniaProperty.Register<PluginIconView, double>(nameof(GlyphSize), 18);

    static readonly Dictionary<string, (Bitmap? Bitmap, int RefCount)> BitmapCache = new(StringComparer.OrdinalIgnoreCase);

    string? _heldPath;
    bool _attached;

    static PluginIconView() {
        DescriptorProperty.Changed.AddClassHandler<PluginIconView>(static (v, _) => v.Refresh());
        GlyphSizeProperty.Changed.AddClassHandler<PluginIconView>(static (v, _) => v.Refresh());
    }

    public PluginIconDescriptor? Descriptor {
        get => GetValue(DescriptorProperty);
        set => SetValue(DescriptorProperty, value);
    }

    public double GlyphSize {
        get => GetValue(GlyphSizeProperty);
        set => SetValue(GlyphSizeProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        _attached = false;
        ReleaseBitmap();
        Content = null;
        base.OnDetachedFromVisualTree(e);
    }

    void Refresh() {
        if (!_attached)
            return;

        var descriptor = Descriptor ?? PluginIconDescriptor.Default;
        if (descriptor.ResourceGeometryKey is { } geometryKey && this.FindResource(geometryKey) is Geometry geometry) {
            ReleaseBitmap();
            Content = CreateVectorIcon(geometry);
            return;
        }

        if (descriptor.BuiltInIcon is { } builtIn) {
            ReleaseBitmap();
            Content = CreateGlyph(builtIn);
            return;
        }

        if (descriptor.ImagePath is { } path && AcquireBitmap(path) is { } bitmap) {
            Content = new Image {
                Source = bitmap,
                Stretch = Stretch.UniformToFill
            };
            return;
        }

        ReleaseBitmap();
        Content = CreateGlyph(Icon.PlugConnected);
    }

    Viewbox CreateVectorIcon(Geometry geometry) {
        var path = new Avalonia.Controls.Shapes.Path { Data = geometry };
        path.Bind(Shape.FillProperty, this.GetResourceObservable("TextFillColorPrimaryBrush"));
        var canvas = new Canvas { Width = 16, Height = 16 };
        canvas.Children.Add(path);
        return new Viewbox {
            Width = GlyphSize,
            Height = GlyphSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = canvas
        };
    }

    FluentIcon CreateGlyph(Icon icon) => new() {
        Icon = icon,
        FontSize = GlyphSize,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    Bitmap? AcquireBitmap(string path) {
        if (string.Equals(_heldPath, path, StringComparison.OrdinalIgnoreCase) &&
            BitmapCache.TryGetValue(path, out var current))
            return current.Bitmap;

        ReleaseBitmap();
        if (!BitmapCache.TryGetValue(path, out var entry)) {
            entry = (TryLoadBitmap(path), 0);
        }
        BitmapCache[path] = (entry.Bitmap, entry.RefCount + 1);
        _heldPath = path;
        return entry.Bitmap;
    }

    void ReleaseBitmap() {
        if (_heldPath == null)
            return;
        var path = _heldPath;
        _heldPath = null;
        if (!BitmapCache.TryGetValue(path, out var entry))
            return;
        int nextCount = entry.RefCount - 1;
        if (nextCount <= 0) {
            BitmapCache.Remove(path);
            entry.Bitmap?.Dispose();
        } else {
            BitmapCache[path] = (entry.Bitmap, nextCount);
        }
    }

    static Bitmap? TryLoadBitmap(string path) {
        if (!File.Exists(path))
            return null;
        try {
            using var stream = File.OpenRead(path);
            return new Bitmap(stream);
        } catch (Exception ex) {
            AppLogging.CreateLogger<PluginIconView>().LogWarning(ex, "Failed to decode plugin icon '{Path}'.", path);
            return null;
        }
    }
}
