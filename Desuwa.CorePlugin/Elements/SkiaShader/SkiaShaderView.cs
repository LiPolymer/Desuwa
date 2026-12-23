using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using SkiaSharp;

namespace Desuwa.CorePlugin.Elements.SkiaShader;

public sealed class SkiaShaderView : Control, IElementView<SkiaShaderElement> {
    static readonly Size DefaultSize = new(480, 300);
    const float StaticPreviewTime = 12.5f;
    const double PhaseWrapSeconds = 7200.0;
    const double MouseSmoothingRate = 12.0;

    SkiaShaderElement? _element;
    ElementContext? _context;
    IDriverValues? _drivers;
    CompiledShaderEffect? _customEffect;
    ShaderPreset? _compiledPreset;
    string? _compiledCustomSource;

    double _phase = StaticPreviewTime;
    double _mouseX = 0.5;
    double _mouseY = 0.5;
    double _targetMouseX = 0.5;
    double _targetMouseY = 0.5;
    bool _frameTickAttached;
    bool _pointerAttached;

    bool IsLive => _context?.Purpose is ScenePurpose.Runtime or ScenePurpose.Editor;

    public void Mount(SkiaShaderElement element, ElementContext context) {
        _element = element;
        _context = context;
        _drivers = context.BindDrivers(OnDriversUpdated);
        _phase = StaticPreviewTime;
        _mouseX = _targetMouseX = 0.5;
        _mouseY = _targetMouseY = 0.5;

        element.PropertyChanged += OnElementPropertyChanged;
        EnsureShaderEffect();
        UpdateSubscriptions();
        SyncPointerTarget(snapIfIdle: true);
        InvalidateVisual();
    }

    public void Unmount() {
        DetachFrameTick();
        DetachPointer();

        if (_element != null)
            _element.PropertyChanged -= OnElementPropertyChanged;

        ReleaseCustomEffect();
        _compiledPreset = null;
        _compiledCustomSource = null;
        _drivers = null;
        _context = null;
        _element = null;
    }

    void OnDriversUpdated(IDriverValues values) {
        _drivers = values;
        if (_element == null)
            return;
        UpdateSubscriptions();
        InvalidateVisual();
        _context?.InvalidatePresentation();
    }

    double EffectiveSpeed => _element is { } e
        ? Math.Clamp(_drivers?.Get(SkiaShaderElement.SpeedField, e.Speed) ?? e.Speed,
            SkiaShaderElement.MinSpeed, SkiaShaderElement.MaxSpeed)
        : 0;

    void OnElementPropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (_element == null)
            return;

        if (e.PropertyName is nameof(SkiaShaderElement.Preset) or nameof(SkiaShaderElement.CustomSksl))
            EnsureShaderEffect();

        if (e.PropertyName is nameof(SkiaShaderElement.IsPlaying)
            or nameof(SkiaShaderElement.Speed)
            or nameof(SkiaShaderElement.PointerReactive)) {
            UpdateSubscriptions();
            if (e.PropertyName == nameof(SkiaShaderElement.PointerReactive))
                SyncPointerTarget(snapIfIdle: true);
        }

        InvalidateVisual();
        _context?.InvalidatePresentation();
    }

    void UpdateSubscriptions() {
        if (_element == null || _context == null || !IsLive) {
            DetachFrameTick();
            DetachPointer();
            return;
        }

        bool shouldTick = _element.IsPlaying && EffectiveSpeed > SkiaShaderElement.StaticSpeedThreshold;
        if (shouldTick && !_frameTickAttached) {
            _frameTickAttached = true;
            _context.FrameTick += OnFrameTick;
        } else if (!shouldTick && _frameTickAttached) {
            DetachFrameTick();
        }

        bool shouldTrackPointer = _element.PointerReactive;
        if (shouldTrackPointer && !_pointerAttached) {
            _pointerAttached = true;
            _context.PointerChanged += OnPointerChanged;
        } else if (!shouldTrackPointer && _pointerAttached) {
            DetachPointer();
            _mouseX = _targetMouseX = 0.5;
            _mouseY = _targetMouseY = 0.5;
        }
    }

    void DetachFrameTick() {
        if (_frameTickAttached && _context != null)
            _context.FrameTick -= OnFrameTick;
        _frameTickAttached = false;
    }

    void DetachPointer() {
        if (_pointerAttached && _context != null)
            _context.PointerChanged -= OnPointerChanged;
        _pointerAttached = false;
    }

    void OnPointerChanged() {
        SyncPointerTarget(snapIfIdle: !_frameTickAttached);
        if (!_frameTickAttached) {
            InvalidateVisual();
            _context?.InvalidatePresentation();
        }
    }

    void SyncPointerTarget(bool snapIfIdle) {
        if (_element is { PointerReactive: true } && _context is { } context && IsLive
            && context.NormalizedPointer is { } pointer) {
            _targetMouseX = Math.Clamp(pointer.X, 0.0, 1.0);
            _targetMouseY = Math.Clamp(pointer.Y, 0.0, 1.0);
        } else {
            _targetMouseX = 0.5;
            _targetMouseY = 0.5;
        }

        if (snapIfIdle) {
            _mouseX = _targetMouseX;
            _mouseY = _targetMouseY;
        }
    }

    void OnFrameTick(TimeSpan delta) {
        if (_element is not { } element)
            return;

        double dt = Math.Max(0.0, delta.TotalSeconds);
        var speed = EffectiveSpeed;
        if (element.IsPlaying && speed > SkiaShaderElement.StaticSpeedThreshold)
            _phase = (_phase + dt * speed) % PhaseWrapSeconds;

        if (element.PointerReactive) {
            double factor = 1.0 - Math.Exp(-dt * MouseSmoothingRate);
            _mouseX += (_targetMouseX - _mouseX) * factor;
            _mouseY += (_targetMouseY - _mouseY) * factor;
        }

        InvalidateVisual();
        _context?.InvalidatePresentation();
    }

    void EnsureShaderEffect() {
        if (_element is not { } element)
            return;

        if (element.Preset != ShaderPreset.Custom) {
            _compiledPreset = element.Preset;
            _compiledCustomSource = null;
            ReleaseCustomEffect();
            element.SetCompileError(null);
            return;
        }

        if (_compiledPreset == ShaderPreset.Custom
            && string.Equals(_compiledCustomSource, element.CustomSksl, StringComparison.Ordinal)) {
            return;
        }

        _compiledPreset = ShaderPreset.Custom;
        _compiledCustomSource = element.CustomSksl;

        var compiled = ShaderPresets.TryCompileCustom(element.CustomSksl, out var error);
        if (compiled != null) {
            ReleaseCustomEffect();
            _customEffect = compiled;
            element.SetCompileError(null);
        } else {
            element.SetCompileError(error);
        }
    }

    void ReleaseCustomEffect() {
        _customEffect?.Release();
        _customEffect = null;
    }

    CompiledShaderEffect? AcquireActiveEffect() {
        if (_element is not { } element)
            return null;

        if (element.Preset == ShaderPreset.Custom && _customEffect is { } custom && custom.TryAddRef())
            return custom;

        var fallback = ShaderPresets.GetBuiltInEffect(element.Preset);
        return fallback.TryAddRef() ? fallback : null;
    }

    protected override Size MeasureOverride(Size availableSize) {
        var infW = double.IsInfinity(availableSize.Width);
        var infH = double.IsInfinity(availableSize.Height);
        if (!infW && !infH)
            return availableSize;
        return new Size(
            infW ? DefaultSize.Width : availableSize.Width,
            infH ? DefaultSize.Height : availableSize.Height);
    }

    public override void Render(DrawingContext context) {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0 || _element is not { } element)
            return;

        var effect = AcquireActiveEffect();
        if (effect == null)
            return;

        bool live = IsLive;
        float time = live ? (float)_phase : StaticPreviewTime;
        float mouseX = live && element.PointerReactive ? (float)_mouseX : 0.5f;
        float mouseY = live && element.PointerReactive ? (float)_mouseY : 0.5f;

        var uniforms = new ShaderUniformValues(
            (float)bounds.Width,
            (float)bounds.Height,
            time,
            mouseX,
            mouseY,
            (float)Math.Clamp(_drivers?.Get(SkiaShaderElement.ScaleField, element.Scale) ?? element.Scale,
                SkiaShaderElement.MinScale, SkiaShaderElement.MaxScale),
            (float)Math.Clamp(_drivers?.Get(SkiaShaderElement.IntensityField, element.Intensity) ?? element.Intensity,
                SkiaShaderElement.MinIntensity, SkiaShaderElement.MaxIntensity),
            (float)Math.Clamp(_drivers?.Get(SkiaShaderElement.ComplexityField, element.Complexity) ?? element.Complexity,
                SkiaShaderElement.MinComplexity, SkiaShaderElement.MaxComplexity),
            _drivers?.Get(SkiaShaderElement.Color1Field, element.Color1) ?? element.Color1,
            _drivers?.Get(SkiaShaderElement.Color2Field, element.Color2) ?? element.Color2,
            _drivers?.Get(SkiaShaderElement.Color3Field, element.Color3) ?? element.Color3,
            _drivers?.Get(SkiaShaderElement.Color4Field, element.Color4) ?? element.Color4);

        using var clip = context.PushClip(bounds);
        context.Custom(new SkiaShaderDrawOperation(bounds, effect, uniforms));
    }

    readonly record struct ShaderUniformValues(
        float Width,
        float Height,
        float Time,
        float MouseX,
        float MouseY,
        float Scale,
        float Intensity,
        float Complexity,
        Color Color1,
        Color Color2,
        Color Color3,
        Color Color4);

    sealed class SkiaShaderDrawOperation(
        Rect bounds,
        CompiledShaderEffect effect,
        ShaderUniformValues uniforms) : ICustomDrawOperation {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context) {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature skia)
                return;

            using var lease = skia.Lease();
            var canvas = lease.SkCanvas;

            using var shaderUniforms = new SKRuntimeEffectUniforms(effect.Effect);
            if (shaderUniforms.Contains("iResolution"))
                shaderUniforms["iResolution"] = new[] { uniforms.Width, uniforms.Height };
            if (shaderUniforms.Contains("iTime"))
                shaderUniforms["iTime"] = uniforms.Time;
            if (shaderUniforms.Contains("iMouse"))
                shaderUniforms["iMouse"] = new[] { uniforms.MouseX, uniforms.MouseY };
            if (shaderUniforms.Contains("iScale"))
                shaderUniforms["iScale"] = uniforms.Scale;
            if (shaderUniforms.Contains("iIntensity"))
                shaderUniforms["iIntensity"] = uniforms.Intensity;
            if (shaderUniforms.Contains("iComplexity"))
                shaderUniforms["iComplexity"] = uniforms.Complexity;
            if (shaderUniforms.Contains("iColor1"))
                shaderUniforms["iColor1"] = ToFloat4(uniforms.Color1);
            if (shaderUniforms.Contains("iColor2"))
                shaderUniforms["iColor2"] = ToFloat4(uniforms.Color2);
            if (shaderUniforms.Contains("iColor3"))
                shaderUniforms["iColor3"] = ToFloat4(uniforms.Color3);
            if (shaderUniforms.Contains("iColor4"))
                shaderUniforms["iColor4"] = ToFloat4(uniforms.Color4);

            using var shader = effect.Effect.ToShader(shaderUniforms);
            if (shader == null)
                return;

            using var paint = new SKPaint { Shader = shader, IsAntialias = true };
            canvas.DrawRect(SKRect.Create(0f, 0f, uniforms.Width, uniforms.Height), paint);
        }

        public void Dispose() => effect.Release();

        static float[] ToFloat4(Color c) => [c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f];
    }
}
