using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Prefabs;

/// <summary>
/// Renders a <see cref="PrefabElement"/> using an isolated nested <see cref="SceneSession"/>
/// and <see cref="SceneSurface"/>, forwarding size, pause, pointer, overrides, and live updates.
/// </summary>
internal sealed class PrefabElementView : Decorator, IElementView<PrefabElement> {
    PrefabElement? _element;
    ElementContext? _parentContext;
    IPrefabResolver? _resolver;
    SceneSession? _subSession;
    SceneSurface? _subSurface;
    bool _pointerSubscribed;

    public void Mount(PrefabElement element, ElementContext context) {
        _element = element;
        _parentContext = context;
        _resolver = context.Services.Get<IPrefabResolver>();

        element.PropertyChanged += OnElementPropertyChanged;
        context.PausedChanged += OnParentPausedChanged;
        if (_resolver != null)
            _resolver.PrefabChanged += OnPrefabChanged;

        RebuildSurface();
    }

    public void Unmount() {
        if (_element != null) {
            _element.PropertyChanged -= OnElementPropertyChanged;
            _element = null;
        }
        if (_parentContext != null) {
            _parentContext.PausedChanged -= OnParentPausedChanged;
            SetPointerSubscribed(false);
            _parentContext = null;
        }
        if (_resolver != null) {
            _resolver.PrefabChanged -= OnPrefabChanged;
            _resolver = null;
        }
        DisposeSurface();
    }

    void OnElementPropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(PrefabElement.PrefabId))
            RebuildSurface();
        else if (e.PropertyName == nameof(PrefabElement.Overrides))
            SyncOverrides();
    }

    void OnPrefabChanged(Guid prefabId) {
        if (_element != null && _element.PrefabId == prefabId)
            RebuildSurface();
    }

    void OnParentPausedChanged(bool paused) => _subSurface?.SetAutomaticPause(paused);

    void OnSubPointerRequirementChanged() =>
        SetPointerSubscribed(_subSurface?.NeedsPointerPreview == true && _parentContext?.Purpose != ScenePurpose.Thumbnail);

    void OnParentPointerChanged() {
        if (_subSurface == null || _parentContext == null)
            return;
        var point = _parentContext.PointerPositionIn(this);
        _subSurface.PreviewPointer(point);
    }

    void SetPointerSubscribed(bool subscribed) {
        if (_pointerSubscribed == subscribed || _parentContext == null)
            return;
        _pointerSubscribed = subscribed;
        if (subscribed)
            _parentContext.PointerChanged += OnParentPointerChanged;
        else
            _parentContext.PointerChanged -= OnParentPointerChanged;
    }

    void RebuildSurface() {
        DisposeSurface();
        if (_element == null || _parentContext == null)
            return;

        if (_element.PrefabId == Guid.Empty) {
            Child = Placeholder("未指定预置");
            return;
        }
        if (_resolver == null) {
            Child = Placeholder("预置解析器不可用");
            return;
        }

        var guard = _parentContext.Services.Get<PrefabStackGuard>() ?? new PrefabStackGuard();
        if (guard.Contains(_element.PrefabId)) {
            Child = Placeholder("预置循环引用");
            return;
        }
        if (!guard.CanEnter(_element.PrefabId)) {
            Child = Placeholder($"预置嵌套超过 {PrefabStackGuard.MaxDepth} 层");
            return;
        }

        var prefab = _resolver.Resolve(_element.PrefabId);
        if (prefab == null) {
            Child = Placeholder("缺少预置");
            return;
        }

        var subPurpose = _parentContext.Purpose == ScenePurpose.Thumbnail
            ? ScenePurpose.Thumbnail
            : ScenePurpose.Preview;
        var subServices = new NestedPrefabServiceProvider(_parentContext.Services, guard.Enter(_element.PrefabId));
        var session = new SceneSession(prefab.Content, _parentContext.Surface.Registry, subPurpose, subServices);
        try {
            ApplyOverrides(session, prefab.Content, _element.Overrides);
            var surface = session.CreateSurface(_parentContext.DisplayName);
            // Let nested prefab content follow the parent placement bounds without unexpected clipping.
            surface.ClipToBounds = false;
            surface.SetAutomaticPause(_parentContext.IsPaused);
            surface.PointerPreviewRequirementChanged += OnSubPointerRequirementChanged;
            _subSession = session;
            _subSurface = surface;
            Child = surface;
            OnSubPointerRequirementChanged();
        } catch {
            session.Dispose();
            Child = Placeholder("预置加载失败");
        }
    }

    void SyncOverrides() {
        if (_element == null || _subSession == null)
            return;
        ApplyOverrides(_subSession, _subSession.Document, _element.Overrides);
    }

    static void ApplyOverrides(SceneSession session, SceneDocument doc, IReadOnlyDictionary<Guid, DriverValue> overrides) {
        if (overrides.Count == 0) {
            session.VariableOverrides.Clear();
            return;
        }
        var filtered = new Dictionary<Guid, DriverValue>();
        foreach (var variable in doc.Variables) {
            if (variable.IsExposed && overrides.TryGetValue(variable.Id, out var ov) && ov.Kind == variable.Kind)
                filtered[variable.Id] = ov;
        }
        session.VariableOverrides.ReplaceAll(filtered);
    }

    void DisposeSurface() {
        SetPointerSubscribed(false);
        if (_subSurface != null) {
            _subSurface.PointerPreviewRequirementChanged -= OnSubPointerRequirementChanged;
            Child = null;
            _subSurface.Dispose();
            _subSurface = null;
        }
        if (_subSession != null) {
            _subSession.Dispose();
            _subSession = null;
        }
    }

    static Control Placeholder(string message) => new Border {
        Background = new SolidColorBrush(Color.FromArgb(140, 96, 96, 96)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(200, 180, 180, 180)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 6),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        Child = new TextBlock {
            Text = message,
            Foreground = Brushes.White,
            FontSize = 12
        }
    };

    sealed class NestedPrefabServiceProvider(IServiceProvider parent, PrefabStackGuard guard) : IServiceProvider {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(PrefabStackGuard) ? guard : parent.GetService(serviceType);
    }
}
