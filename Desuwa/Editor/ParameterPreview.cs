using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Editor;

/// <summary>Scrub a private document without mutating the desktop or its history.</summary>
internal sealed class ParameterPreview : Decorator, IDisposable {
    readonly Dictionary<Guid, ExposedParameter> _parameters;
    readonly SceneSession _session;

    internal ParameterPreview(SceneSurface author) {
        var serializer = new SceneSerializer(author.Registry);
        var copy = serializer.Deserialize(serializer.Serialize(author.Document));
        _parameters = ParameterCatalog.Resolve(copy, author.Registry).ToDictionary(p => p.Id);
        _session = SceneSession.CreateIsolated(copy, author.Registry, ScenePurpose.Preview, author.Services);
        var root = new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, BorderThickness = new Thickness(1) };
        root.Bind(Border.BackgroundProperty, root.GetResourceObservable("SubtleFillColorTertiaryBrush"));
        root.Bind(Border.BorderBrushProperty, root.GetResourceObservable("CardStrokeColorDefaultBrush"));
        Child = root;
        try {
            var surface = _session.CreateSurface();
            surface.Width = author.Bounds.Width > 0 ? author.Bounds.Width : 1920;
            surface.Height = author.Bounds.Height > 0 ? author.Bounds.Height : 1080;
            surface.TargetFps = 24;
            root.Child = new Viewbox { Child = surface, Stretch = Stretch.Uniform, IsHitTestVisible = false };
        } catch (Exception ex) {
            _session.Dispose();
            root.Child = new TextBlock { Text = $"无法预览：{ex.Message}", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12) };
        }
    }

    internal void Set(Guid id, ParameterValue value) {
        if (_parameters.TryGetValue(id, out var parameter)) parameter.SetDefault(value);
    }

    internal void Reset(Guid id) {
        if (_parameters.TryGetValue(id, out var parameter)) parameter.SetDefault(parameter.DefaultValue);
    }

    public void Dispose() {
        Child = null;
        _session.Dispose();
    }
}
