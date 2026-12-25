using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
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
    IDisposable? _driverHandle;
    readonly List<(ExposedParameter Parameter, string Slot)> _exposed = [];
    readonly List<(ExposedParameter Parameter, string Slot)> _driven = [];
    readonly Dictionary<Guid, ParameterValue> _resolved = [];
    long _structureVersion;
    bool _pointerSubscribed;
    bool _inPlaceEditing;
    bool _dirtyWhileEditing;

    internal SceneSession? SubSession => _subSession;
    internal SceneSurface? SubSurface => _subSurface;

    internal void SetInPlaceEditing(bool editing) {
        _inPlaceEditing = editing;
        if (!editing && _dirtyWhileEditing) {
            _dirtyWhileEditing = false;
            RebuildSurface();
        }
    }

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
        if (_element == null || _element.PrefabId != prefabId)
            return;
        if (!Dispatcher.UIThread.CheckAccess()) {
            Dispatcher.UIThread.Post(() => ApplyPrefabChanged(prefabId));
            return;
        }
        ApplyPrefabChanged(prefabId);
    }

    void ApplyPrefabChanged(Guid prefabId) {
        if (_element == null || _element.PrefabId != prefabId)
            return;
        if (_inPlaceEditing) {
            _dirtyWhileEditing = true;
            return;
        }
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

        // Preserve editable runtime mode when hosted in an editable parent scene so in-place editing works seamlessly.
        var subPurpose = _parentContext.Purpose switch {
            ScenePurpose.Thumbnail => ScenePurpose.Thumbnail,
            ScenePurpose.Preview => ScenePurpose.Preview,
            _ => ScenePurpose.Runtime
        };
        var subServices = new NestedPrefabServiceProvider(_parentContext.Services, guard.Enter(_element.PrefabId));
        var session = new SceneSession(prefab.Content, _parentContext.Surface.Registry, subPurpose, subServices);
        try {
            var slots = new Dictionary<string, DriverSlot>(StringComparer.Ordinal);
            foreach (var parameter in ParameterCatalog.Resolve(prefab.Content, session.Registry)) {
                var key = PrefabElement.SlotIdFor(parameter.Id);
                if (parameter.Drivable)
                    slots.Add(key, PrefabElement.CreateParameterSlot(parameter.Descriptor));
                _exposed.Add((parameter, key));
            }
            RefreshTargets(_element);
            session.VariableOverrides.ReplaceAll(_resolved);
            var surface = session.CreateSurface(_parentContext.DisplayName);
            // Let nested prefab content follow the parent placement bounds without unexpected clipping.
            surface.ClipToBounds = false;
            surface.SetAutomaticPause(_parentContext.IsPaused);
            surface.PointerPreviewRequirementChanged += OnSubPointerRequirementChanged;
            _subSession = session;
            _subSurface = surface;
            Child = surface;

            if (slots.Count > 0)
                _parentContext.BindDrivers(slots, ApplyDrivenVariables, out _driverHandle);

            OnSubPointerRequirementChanged();
        } catch {
            if (_subSession == null)
                session.Dispose();
            DisposeSurface();
            Child = Placeholder("预置加载失败");
        }
    }

    void RefreshTargets(PrefabElement element) {
        _structureVersion = element.Drivers.StructureVersion;
        _driven.Clear();
        _resolved.Clear();
        foreach (var (parameter, slot) in _exposed) {
            if (parameter.Drivable && element.Drivers.Get(slot).Count != 0)
                _driven.Add((parameter, slot));
            if (element.Overrides.TryGetValue(parameter.Id, out var value) && parameter.Accepts(value))
                _resolved.Add(parameter.Id, value);
        }
    }

    void ApplyDrivenVariables(IDriverValues values) {
        if (_element == null || _subSession == null)
            return;
        if (_structureVersion != _element.Drivers.StructureVersion)
            RefreshTargets(_element);
        foreach (var (parameter, slotId) in _driven) {
            var variable = parameter.Descriptor;
            var baseValue = _element.Overrides.TryGetValue(variable.Id, out var ov) && parameter.Accepts(ov) && ov.TryGetSignal(out var sig)
                ? sig : variable.DefaultValue.Signal;
            var next = baseValue.Kind switch {
                DriverValueKind.Vector2 => DriverValue.FromVector(values.GetVector(slotId, baseValue.AsVector())),
                DriverValueKind.Bool => DriverValue.FromBool(values.GetBool(slotId, baseValue.AsBool())),
                DriverValueKind.Color => DriverValue.FromColor(values.GetColor(slotId, baseValue.AsColor())),
                DriverValueKind.String => DriverValue.FromString(values.GetString(slotId, baseValue.AsString())),
                _ => DriverValue.FromNumber(values.GetNumber(slotId, baseValue.AsNumber()))
            };
            if (variable.Clamp && next.Kind is DriverValueKind.Number or DriverValueKind.Vector2)
                next = next.Clamp(variable.Min, variable.Max);
            _resolved[variable.Id] = ParameterValue.FromSignal(next);
        }
        _subSession.VariableOverrides.ReplaceAll(_resolved);
    }

    void SyncOverrides() {
        if (_element == null || _subSession == null)
            return;
        // A static field can change without changing any driven output. Keep the
        // last sampled values until the parent binding publishes its next result.
        foreach (var (parameter, slot) in _exposed) {
            if (parameter.Drivable && _element.Drivers.Get(slot).Count != 0) continue;
            if (_element.Overrides.TryGetValue(parameter.Id, out var value) && parameter.Accepts(value))
                _resolved[parameter.Id] = value;
            else
                _resolved.Remove(parameter.Id);
        }
        _subSession.VariableOverrides.ReplaceAll(_resolved);
    }

    void DisposeSurface() {
        SetPointerSubscribed(false);
        _driverHandle?.Dispose();
        _driverHandle = null;
        _exposed.Clear();
        _driven.Clear();
        _resolved.Clear();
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
