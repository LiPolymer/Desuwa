using System.Collections.Concurrent;
using Avalonia.Media;
using SkiaSharp;

namespace Desuwa.CorePlugin.Elements.SkiaShader;

internal readonly record struct ShaderPresetDefaults(
    Color Color1,
    Color Color2,
    Color Color3,
    Color Color4,
    double Speed,
    double Scale,
    double Intensity,
    double Complexity);

/// <summary>Thread-safe reference-counted wrapper around <see cref="SKRuntimeEffect"/> for render-thread draw operations.</summary>
internal sealed class CompiledShaderEffect {
    public SKRuntimeEffect Effect { get; }
    int _refCount = 1;

    public CompiledShaderEffect(SKRuntimeEffect effect) => Effect = effect;

    public bool TryAddRef() {
        while (true) {
            int current = Volatile.Read(ref _refCount);
            if (current <= 0)
                return false;
            if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
                return true;
        }
    }

    public void Release() {
        if (Interlocked.Decrement(ref _refCount) == 0)
            Effect.Dispose();
    }
}

internal static class ShaderPresets {
    internal static readonly Color DefaultColor1 = Color.Parse("#FF0D102B");
    internal static readonly Color DefaultColor2 = Color.Parse("#FF6D28D9");
    internal static readonly Color DefaultColor3 = Color.Parse("#FF06B6D4");
    internal static readonly Color DefaultColor4 = Color.Parse("#FFF472B6");

    static readonly ConcurrentDictionary<ShaderPreset, CompiledShaderEffect> BuiltInCache = new();

    internal static ShaderPresetDefaults GetDefaults(ShaderPreset preset) => preset switch {
        ShaderPreset.MeshGradient => new(
            DefaultColor1,
            DefaultColor2,
            DefaultColor3,
            DefaultColor4,
            Speed: 1.0, Scale: 1.0, Intensity: 0.7, Complexity: 0.5),
        ShaderPreset.Aurora => new(
            Color.Parse("#FF040B1A"),
            Color.Parse("#FF10B981"),
            Color.Parse("#FF22D3EE"),
            Color.Parse("#FFA855F7"),
            Speed: 0.9, Scale: 1.0, Intensity: 0.75, Complexity: 0.6),
        ShaderPreset.Nebula => new(
            Color.Parse("#FF090418"),
            Color.Parse("#FF4F46E5"),
            Color.Parse("#FFEC4899"),
            Color.Parse("#FFF59E0B"),
            Speed: 0.75, Scale: 1.1, Intensity: 0.75, Complexity: 0.65),
        ShaderPreset.Ripples => new(
            Color.Parse("#FF082032"),
            Color.Parse("#FF0284C7"),
            Color.Parse("#FF38BDF8"),
            Color.Parse("#FFE0F2FE"),
            Speed: 1.1, Scale: 1.0, Intensity: 0.72, Complexity: 0.5),
        ShaderPreset.CyberGrid => new(
            Color.Parse("#FF090514"),
            Color.Parse("#FF7C3AED"),
            Color.Parse("#FF06B6D4"),
            Color.Parse("#FFF43F5E"),
            Speed: 1.0, Scale: 1.0, Intensity: 0.8, Complexity: 0.55),
        ShaderPreset.Halftone => new(
            Color.Parse("#FF0F172A"),
            Color.Parse("#FF1E293B"),
            Color.Parse("#FF6366F1"),
            Color.Parse("#FF38BDF8"),
            Speed: 1.0, Scale: 1.0, Intensity: 0.75, Complexity: 0.5),
        _ => new(
            DefaultColor1,
            DefaultColor2,
            DefaultColor3,
            DefaultColor4,
            Speed: 1.0, Scale: 1.0, Intensity: 0.7, Complexity: 0.5)
    };

    internal static string GetSource(ShaderPreset preset) => preset switch {
        ShaderPreset.MeshGradient => MeshGradientSksl,
        ShaderPreset.Aurora => AuroraSksl,
        ShaderPreset.Nebula => NebulaSksl,
        ShaderPreset.Ripples => RipplesSksl,
        ShaderPreset.CyberGrid => CyberGridSksl,
        ShaderPreset.Halftone => HalftoneSksl,
        _ => CustomStarterTemplate
    };

    internal static CompiledShaderEffect GetBuiltInEffect(ShaderPreset preset) {
        var resolved = preset == ShaderPreset.Custom ? ShaderPreset.MeshGradient : preset;
        return BuiltInCache.GetOrAdd(resolved, static key => {
            var source = GetSource(key);
            var effect = SKRuntimeEffect.CreateShader(source, out var errors);
            if (effect == null)
                throw new InvalidOperationException($"Built-in SkSL preset '{key}' failed to compile: {errors}");
            return new CompiledShaderEffect(effect);
        });
    }

    internal static CompiledShaderEffect? TryCompileCustom(string source, out string? error) {
        if (string.IsNullOrWhiteSpace(source)) {
            error = "SkSL 代码不能为空。";
            return null;
        }
        var effect = SKRuntimeEffect.CreateShader(source, out var errors);
        if (effect == null) {
            error = string.IsNullOrWhiteSpace(errors) ? "未知 SkSL 编译错误。" : errors.Trim();
            return null;
        }
        error = null;
        return new CompiledShaderEffect(effect);
    }

    internal const string CustomStarterTemplate = """
        uniform float2 iResolution;
        uniform float iTime;
        uniform float2 iMouse;
        uniform float iScale;
        uniform float iIntensity;
        uniform float iComplexity;
        uniform half4 iColor1;
        uniform half4 iColor2;
        uniform half4 iColor3;
        uniform half4 iColor4;

        half4 main(float2 fragCoord) {
            float2 uv = fragCoord / max(iResolution, float2(1.0));
            float2 p = (uv - iMouse) * max(iScale, 0.1);
            float wave = 0.5 + 0.5 * sin(p.x * 4.5 + iTime * 0.9 + sin(p.y * 3.2 - iTime * 0.6) * (0.5 + iComplexity));
            float radial = exp(-dot(p, p) * (1.8 - 0.8 * iIntensity));

            float3 baseCol = mix(float3(iColor1.rgb), float3(iColor2.rgb), smoothstep(0.0, 1.0, uv.y * 0.7 + wave * 0.3));
            float3 glowCol = mix(float3(iColor3.rgb), float3(iColor4.rgb), wave);
            float3 col = mix(baseCol, glowCol, clamp(radial * (0.4 + 0.6 * iIntensity) + wave * 0.25, 0.0, 1.0));

            float alpha = clamp(mix(float(iColor1.a), float(iColor3.a), wave * 0.5 + radial * 0.5), 0.0, 1.0);
            return half4(half3(col * alpha), half(alpha));
        }
        """;

    // 1. Organic flowing multi-point color mesh with interleaved gradient noise dither
    internal const string MeshGradientSksl = """
        uniform float2 iResolution;
        uniform float iTime;
        uniform float2 iMouse;
        uniform float iScale;
        uniform float iIntensity;
        uniform float iComplexity;
        uniform half4 iColor1;
        uniform half4 iColor2;
        uniform half4 iColor3;
        uniform half4 iColor4;

        float ign(float2 p) {
            return fract(52.9829189 * fract(dot(p, float2(0.06711056, 0.00583715))));
        }

        half4 main(float2 fragCoord) {
            float2 res = max(iResolution, float2(1.0));
            float2 uv = fragCoord / res;
            float aspect = res.x / res.y;
            float t = iTime * 0.38;
            float scale = max(iScale, 0.2);

            float2 warp = float2(
                sin(uv.y * 3.1 * scale + t * 1.1) * cos(uv.x * 2.4 * scale - t * 0.7),
                cos(uv.x * 3.3 * scale - t * 0.9) * sin(uv.y * 2.7 * scale + t * 0.8)
            );
            float warpAmp = 0.06 + 0.14 * iComplexity;
            float2 mShift = (iMouse - float2(0.5)) * 0.28;
            float2 p = uv + warp * warpAmp - mShift * 0.35;

            float2 c1 = float2(0.24 + 0.18 * sin(t * 0.83), 0.28 + 0.20 * cos(t * 0.67));
            float2 c2 = float2(0.76 + 0.17 * cos(t * 0.71 + 1.4), 0.26 + 0.18 * sin(t * 0.91 + 0.5));
            float2 c3 = float2(0.28 + 0.20 * cos(t * 0.59 + 2.6), 0.74 + 0.18 * sin(t * 0.79 + 1.9));
            float2 c4 = float2(0.72 + 0.19 * sin(t * 0.63 + 4.1), 0.72 + 0.19 * cos(t * 0.87 + 3.2)) + mShift * 0.45;

            float sharp = (1.6 + 2.4 * iIntensity) * scale;
            float2 d1 = (p - c1) * float2(aspect, 1.0);
            float2 d2 = (p - c2) * float2(aspect, 1.0);
            float2 d3 = (p - c3) * float2(aspect, 1.0);
            float2 d4 = (p - c4) * float2(aspect, 1.0);

            float w1 = exp(-dot(d1, d1) * sharp);
            float w2 = exp(-dot(d2, d2) * sharp * 1.12);
            float w3 = exp(-dot(d3, d3) * sharp * 1.06);
            float w4 = exp(-dot(d4, d4) * sharp * 1.18);

            float wSum = w1 + w2 + w3 + w4 + 0.0001;
            float3 col = (float3(iColor1.rgb) * w1 +
                          float3(iColor2.rgb) * w2 +
                          float3(iColor3.rgb) * w3 +
                          float3(iColor4.rgb) * w4) / wSum;

            float sheen = 0.5 + 0.5 * sin((p.x + p.y) * 3.0 * scale - t * 1.2 + warp.x * 2.5);
            col += float3(iColor3.rgb + iColor4.rgb) * (0.04 * iIntensity * sheen * sheen);

            float lum = dot(col, float3(0.299, 0.587, 0.114));
            col = mix(float3(lum), col, 0.88 + 0.28 * iIntensity);
            col = clamp(col + (ign(fragCoord) - 0.5) * (1.8 / 255.0), 0.0, 1.0);

            float alpha = clamp((float(iColor1.a) * w1 + float(iColor2.a) * w2 + float(iColor3.a) * w3 + float(iColor4.a) * w4) / wSum, 0.0, 1.0);
            return half4(half3(col * alpha), half(alpha));
        }
        """;

    // 2. Ethereal vertical undulating northern lights ribbons over deep night sky
    internal const string AuroraSksl = """
        uniform float2 iResolution;
        uniform float iTime;
        uniform float2 iMouse;
        uniform float iScale;
        uniform float iIntensity;
        uniform float iComplexity;
        uniform half4 iColor1;
        uniform half4 iColor2;
        uniform half4 iColor3;
        uniform half4 iColor4;

        float hash21(float2 p) {
            p = fract(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return fract(p.x * p.y);
        }

        float noise2(float2 p) {
            float2 i = floor(p);
            float2 f = fract(p);
            float2 u = f * f * (3.0 - 2.0 * f);
            float a = hash21(i);
            float b = hash21(i + float2(1.0, 0.0));
            float c = hash21(i + float2(0.0, 1.0));
            float d = hash21(i + float2(1.0, 1.0));
            return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
        }

        float ign(float2 p) {
            return fract(52.9829189 * fract(dot(p, float2(0.06711056, 0.00583715))));
        }

        half4 main(float2 fragCoord) {
            float2 res = max(iResolution, float2(1.0));
            float2 uv = fragCoord / res;
            float aspect = res.x / res.y;
            float t = iTime * 0.45;
            float scale = max(iScale, 0.2);

            float3 sky = mix(float3(iColor1.rgb) * 0.65, float3(iColor1.rgb) * 1.25 + float3(0.02, 0.03, 0.06), smoothstep(0.0, 1.0, uv.y));

            float2 starGrid = uv * float2(aspect, 1.0) * 65.0 * scale;
            float2 starCell = floor(starGrid);
            float2 starUv = fract(starGrid) - 0.5;
            float starRnd = hash21(starCell);
            float starVis = step(0.955 - 0.04 * iComplexity, starRnd);
            float twinkle = 0.55 + 0.45 * sin(t * 2.4 + starRnd * 37.0);
            float starDist = length(starUv - (float2(hash21(starCell + 7.1), hash21(starCell + 13.7)) - 0.5) * 0.55);
            float star = starVis * twinkle * smoothstep(0.14, 0.01, starDist) * smoothstep(0.95, 0.15, uv.y);
            sky += float3(0.85, 0.93, 1.0) * star * 0.65;

            float3 auroraAccum = float3(0.0);
            float mouseOffset = (iMouse.x - 0.5) * 0.6;
            float horizonY = 0.72 + (iMouse.y - 0.5) * 0.12;

            for (int i = 0; i < 4; i++) {
                float fi = float(i);
                float layerSpeed = t * (0.42 + fi * 0.11);
                float x = (uv.x - 0.5) * aspect * scale + mouseOffset * (0.4 + fi * 0.18);
                float wave = sin(x * (1.8 + fi * 0.45) + layerSpeed) * 0.11
                           + sin(x * (3.7 - fi * 0.3) - layerSpeed * 1.35) * (0.045 + 0.045 * iComplexity);
                float n = noise2(float2(x * 2.4 + fi * 5.2, layerSpeed * 0.65));
                wave += (n - 0.5) * (0.08 + 0.12 * iComplexity);

                float curtainBase = horizonY - 0.08 * fi + wave;
                float dy = curtainBase - uv.y;
                float upward = smoothstep(-0.04, 0.03, dy) * exp(-max(dy, 0.0) * (3.6 - 1.1 * iIntensity));
                float shimmer = 0.6 + 0.4 * noise2(float2(x * 11.0 + fi * 3.1, t * 0.8 + uv.y * 2.0));
                float ribbon = upward * shimmer;

                float heightMix = clamp(dy * 2.4, 0.0, 1.0);
                float3 lowCol = mix(float3(iColor2.rgb), float3(iColor3.rgb), 0.35 + 0.35 * sin(x * 1.6 + fi + t * 0.4));
                float3 highCol = mix(float3(iColor3.rgb), float3(iColor4.rgb), heightMix);
                float3 layerCol = mix(lowCol, highCol, smoothstep(0.05, 0.85, heightMix));

                auroraAccum += layerCol * ribbon * (0.55 - fi * 0.08);
            }

            float3 col = sky + auroraAccum * (0.45 + 1.15 * iIntensity);
            col = col / (1.0 + col * 0.18);
            col = clamp(col + (ign(fragCoord) - 0.5) * (1.8 / 255.0), 0.0, 1.0);

            float alpha = clamp(float(iColor1.a), 0.0, 1.0);
            return half4(half3(col * alpha), half(alpha));
        }
        """;

    // 3. Soft FBM domain-warped cosmic nebula clouds
    internal const string NebulaSksl = """
        uniform float2 iResolution;
        uniform float iTime;
        uniform float2 iMouse;
        uniform float iScale;
        uniform float iIntensity;
        uniform float iComplexity;
        uniform half4 iColor1;
        uniform half4 iColor2;
        uniform half4 iColor3;
        uniform half4 iColor4;

        float hash21(float2 p) {
            p = fract(p * float2(234.34, 435.345));
            p += dot(p, p + 34.23);
            return fract(p.x * p.y);
        }

        float noise2(float2 p) {
            float2 i = floor(p);
            float2 f = fract(p);
            float2 u = f * f * (3.0 - 2.0 * f);
            return mix(
                mix(hash21(i), hash21(i + float2(1.0, 0.0)), u.x),
                mix(hash21(i + float2(0.0, 1.0)), hash21(i + float2(1.0, 1.0)), u.x),
                u.y);
        }

        float fbm(float2 p, float complexity) {
            float val = 0.0;
            float amp = 0.5;
            float2x2 rot = float2x2(0.80, 0.60, -0.60, 0.80);
            for (int i = 0; i < 5; i++) {
                float fi = float(i);
                float octaveMask = smoothstep(fi - 1.0, fi, 1.4 + complexity * 3.6);
                val += amp * octaveMask * noise2(p);
                p = rot * p * 2.02 + float2(17.1, 31.7);
                amp *= 0.5;
            }
            return val;
        }

        float ign(float2 p) {
            return fract(52.9829189 * fract(dot(p, float2(0.06711056, 0.00583715))));
        }

        half4 main(float2 fragCoord) {
            float2 res = max(iResolution, float2(1.0));
            float2 uv = fragCoord / res;
            float minDim = max(min(res.x, res.y), 1.0);
            float2 p = (fragCoord - 0.5 * res) / minDim * 2.4 * max(iScale, 0.2);
            float t = iTime * 0.18;
            float2 mousePush = (iMouse - float2(0.5)) * 1.1;
            p -= mousePush * 0.35;

            float2 q = float2(
                fbm(p + float2(0.0, t * 0.7), iComplexity),
                fbm(p + float2(5.2, -t * 0.5), iComplexity)
            );
            float2 r = float2(
                fbm(p + 2.4 * q + float2(1.7, 9.2) + float2(t * 0.55, -t * 0.35), iComplexity),
                fbm(p + 2.4 * q + float2(8.3, 2.8) + float2(-t * 0.4, t * 0.45), iComplexity)
            );
            float f = fbm(p + 2.1 * r, iComplexity);

            float density = clamp(f * 1.15, 0.0, 1.0);
            float filament = pow(clamp(1.0 - abs(f - 0.52) * 3.2, 0.0, 1.0), 2.0);
            float core = pow(clamp(dot(q, r) * 1.4, 0.0, 1.0), 1.6);

            float3 col = mix(float3(iColor1.rgb), float3(iColor2.rgb), smoothstep(0.15, 0.72, density));
            col = mix(col, float3(iColor3.rgb), smoothstep(0.35, 0.92, length(q) * 0.9) * (0.45 + 0.55 * iIntensity));
            col += float3(iColor4.rgb) * (filament * 0.48 + core * 0.35) * (0.35 + 0.95 * iIntensity);

            float2 mDist = uv - iMouse;
            mDist.x *= res.x / res.y;
            float pointerGlow = exp(-dot(mDist, mDist) * 7.5) * 0.22 * iIntensity;
            col += float3(iColor4.rgb) * pointerGlow;

            col = clamp(col + (ign(fragCoord) - 0.5) * (1.8 / 255.0), 0.0, 1.0);
            float alpha = clamp(mix(float(iColor1.a), float(iColor3.a), density * 0.5), 0.0, 1.0);
            return half4(half3(col * alpha), half(alpha));
        }
        """;

    // 4. Concentric interference water ripples with smooth specular sheen
    internal const string RipplesSksl = """
        uniform float2 iResolution;
        uniform float iTime;
        uniform float2 iMouse;
        uniform float iScale;
        uniform float iIntensity;
        uniform float iComplexity;
        uniform half4 iColor1;
        uniform half4 iColor2;
        uniform half4 iColor3;
        uniform half4 iColor4;

        float waveHeight(float2 p, float2 c0, float t, float freq, float complexity) {
            float d0 = length(p - c0);
            float h = sin(d0 * freq - t * 2.8) * exp(-d0 * 0.85);

            float2 c1 = float2(-0.34 * cos(t * 0.27), 0.24 * sin(t * 0.33));
            float2 c2 = float2(0.36 * sin(t * 0.31), -0.26 * cos(t * 0.23));
            float d1 = length(p - c1);
            float d2 = length(p - c2);

            float secondary = sin(d1 * (freq * 1.15) - t * 2.4 + 1.3) * exp(-d1 * 1.05)
                            + sin(d2 * (freq * 0.92) - t * 2.1 + 2.7) * exp(-d2 * 1.05);
            return h + secondary * (0.25 + 0.55 * complexity);
        }

        half4 main(float2 fragCoord) {
            float2 res = max(iResolution, float2(1.0));
            float minDim = max(min(res.x, res.y), 1.0);
            float2 p = (fragCoord - 0.5 * res) / minDim;
            float2 c0 = (iMouse * res - 0.5 * res) / minDim;
            float t = iTime * 0.85;
            float freq = 18.0 * max(iScale, 0.2);

            float eps = 0.004;
            float hC = waveHeight(p, c0, t, freq, iComplexity);
            float hX = waveHeight(p + float2(eps, 0.0), c0, t, freq, iComplexity);
            float hY = waveHeight(p + float2(0.0, eps), c0, t, freq, iComplexity);

            float amp = 0.14 + 0.28 * iIntensity;
            float3 normal = normalize(float3((hC - hX) * amp / eps, (hC - hY) * amp / eps, 1.0));
            float3 lightDir = normalize(float3(-0.38, -0.52, 0.76));
            float3 viewDir = float3(0.0, 0.0, 1.0);
            float3 halfVec = normalize(lightDir + viewDir);

            float diffuse = max(dot(normal, lightDir), 0.0);
            float specular = pow(max(dot(normal, halfVec), 0.0), 28.0 + 36.0 * iIntensity);
            float fresnel = pow(1.0 - max(normal.z, 0.0), 2.2);

            float depth = clamp(0.5 + 0.35 * hC, 0.0, 1.0);
            float3 col = mix(float3(iColor1.rgb), float3(iColor2.rgb), smoothstep(0.1, 0.9, depth));
            col = mix(col, float3(iColor3.rgb), clamp(diffuse * 0.55 + fresnel * 0.65, 0.0, 1.0) * (0.4 + 0.6 * iIntensity));
            col += float3(iColor4.rgb) * specular * (0.35 + 0.95 * iIntensity);
            col = clamp(col, 0.0, 1.0);

            float alpha = clamp(mix(float(iColor1.a), float(iColor3.a), depth * 0.5), 0.0, 1.0);
            return half4(half3(col * alpha), half(alpha));
        }
        """;

    // 5. Crisp anti-aliased perspective luminous grid + pulse scanline (no fwidth/dFdx)
    internal const string CyberGridSksl = """
        uniform float2 iResolution;
        uniform float iTime;
        uniform float2 iMouse;
        uniform float iScale;
        uniform float iIntensity;
        uniform float iComplexity;
        uniform half4 iColor1;
        uniform half4 iColor2;
        uniform half4 iColor3;
        uniform half4 iColor4;

        half4 main(float2 fragCoord) {
            float2 res = max(iResolution, float2(1.0));
            float2 uv = fragCoord / res;
            float aspect = res.x / res.y;
            float t = iTime * 0.9;
            float scale = max(iScale, 0.2);

            float horizon = clamp(0.38 + (iMouse.y - 0.5) * 0.16, 0.2, 0.65);
            float skyT = clamp((horizon - uv.y) / max(horizon, 0.01), 0.0, 1.0);
            float3 skyCol = mix(float3(iColor2.rgb) * 0.55, float3(iColor1.rgb), pow(skyT, 0.72));

            float2 sunPos = float2(0.5 + (iMouse.x - 0.5) * 0.2, horizon - 0.12);
            float2 sunD = (uv - sunPos) * float2(aspect, 1.0);
            float sunDist = length(sunD);
            float sunDisc = smoothstep(0.16, 0.153, sunDist);
            float sunStripe = smoothstep(-0.08, 0.08, sin(uv.y * 130.0 - t * 2.0) + (uv.y - horizon + 0.14) * 5.0);
            float3 sunCol = mix(float3(iColor4.rgb), float3(iColor3.rgb), clamp((horizon - uv.y) * 3.5, 0.0, 1.0));
            skyCol = mix(skyCol, sunCol, sunDisc * sunStripe * (0.4 + 0.6 * iIntensity));
            skyCol += float3(iColor2.rgb) * exp(-sunDist * 4.5) * (0.35 + 0.55 * iIntensity);

            float groundDepth = uv.y - horizon;
            float inGround = step(0.0, groundDepth);
            float z = 0.28 / max(groundDepth, 0.003);
            float gx = (uv.x - 0.5 - (iMouse.x - 0.5) * 0.25) * aspect * z * 2.2 * scale;
            float gz = z * 1.45 * scale + t * 1.8;

            float2 gridCoord = float2(gx, gz);
            float2 cell = abs(fract(gridCoord - 0.5) - 0.5);
            float pxScale = 1.0 / max(min(res.x, res.y), 1.0);
            float2 aa = float2(z * 2.5 * scale * pxScale, z * z * 3.0 * scale * pxScale) + float2(0.018);

            float lineX = 1.0 - smoothstep(0.0, aa.x, cell.x);
            float lineZ = 1.0 - smoothstep(0.0, aa.y, cell.y);
            float majorGrid = max(lineX, lineZ);

            float2 subCell = abs(fract(gridCoord * 2.0 - 0.5) - 0.5);
            float subGrid = max(1.0 - smoothstep(0.0, aa.x * 1.8, subCell.x), 1.0 - smoothstep(0.0, aa.y * 1.8, subCell.y));
            float gridMask = clamp(majorGrid + subGrid * 0.28 * iComplexity, 0.0, 1.0);

            float fade = exp(-z * 0.095) * smoothstep(0.0, 0.035, groundDepth);
            float scanPos = fract(t * 0.24) * 14.0;
            float scanWave = exp(-abs(z - scanPos) * 0.9);

            float3 groundCol = float3(iColor1.rgb) * 0.88;
            float3 neonCol = mix(float3(iColor3.rgb), float3(iColor4.rgb), scanWave * 0.85);
            groundCol += neonCol * gridMask * fade * (0.6 + 1.2 * iIntensity);
            groundCol += float3(iColor4.rgb) * scanWave * fade * 0.22 * iIntensity;

            float horizonGlow = exp(-abs(uv.y - horizon) * (24.0 - 10.0 * iIntensity));
            float3 col = mix(skyCol, groundCol, inGround);
            col += mix(float3(iColor2.rgb), float3(iColor4.rgb), 0.35) * horizonGlow * (0.45 + 0.65 * iIntensity);
            col = clamp(col, 0.0, 1.0);

            float alpha = clamp(float(iColor1.a), 0.0, 1.0);
            return half4(half3(col * alpha), half(alpha));
        }
        """;

    // 6. Minimalist geometric dot-matrix wave field with crisp analytical AA
    internal const string HalftoneSksl = """
        uniform float2 iResolution;
        uniform float iTime;
        uniform float2 iMouse;
        uniform float iScale;
        uniform float iIntensity;
        uniform float iComplexity;
        uniform half4 iColor1;
        uniform half4 iColor2;
        uniform half4 iColor3;
        uniform half4 iColor4;

        half4 main(float2 fragCoord) {
            float2 res = max(iResolution, float2(1.0));
            float minDim = max(min(res.x, res.y), 1.0);
            float2 uv = fragCoord / res;
            float t = iTime * 1.05;

            float density = 18.0 * max(iScale, 0.2);
            float2 gridPos = (fragCoord - 0.5 * res) / minDim * density;
            float2 cellId = floor(gridPos + 0.5);
            float2 cellUv = gridPos - cellId;

            float2 normCell = cellId / density;
            float2 normMouse = (iMouse * res - 0.5 * res) / minDim;
            float mDist = length(normCell - normMouse);

            float wave1 = sin(normCell.x * 5.2 + normCell.y * 3.4 - t * 1.7);
            float wave2 = cos(length(normCell) * 8.0 - t * 2.1);
            float wave3 = sin((normCell.x - normCell.y) * 7.5 + t * 1.3);
            float ripple = sin(mDist * 14.0 - t * 3.2) * exp(-mDist * 2.4);

            float field = mix(wave1, (wave1 + wave2) * 0.5, 0.5)
                        + wave3 * 0.35 * iComplexity
                        + ripple * (0.35 + 0.45 * iIntensity);
            float normField = clamp(0.5 + 0.42 * field, 0.0, 1.0);

            float minR = 0.08;
            float maxR = 0.24 + 0.23 * iIntensity;
            float radius = mix(minR, maxR, normField);

            float aa = max(density / minDim * 1.15, 0.02);
            float dist = length(cellUv);
            float dotMask = 1.0 - smoothstep(radius - aa, radius + aa, dist);
            float halo = exp(-max(dist - radius, 0.0) * 6.5) * 0.18 * iIntensity * normField;

            float3 bgCol = mix(float3(iColor1.rgb), float3(iColor2.rgb), clamp(uv.y * 0.75 + uv.x * 0.25, 0.0, 1.0));
            float3 dotCol = mix(float3(iColor3.rgb), float3(iColor4.rgb), smoothstep(0.15, 0.9, normField));

            float3 col = mix(bgCol, dotCol, dotMask);
            col += dotCol * halo * (1.0 - dotMask);
            col = clamp(col, 0.0, 1.0);

            float alpha = clamp(mix(float(iColor1.a), max(float(iColor3.a), float(iColor4.a)), dotMask), 0.0, 1.0);
            return half4(half3(col * alpha), half(alpha));
        }
        """;
}
