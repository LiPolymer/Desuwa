namespace Desuwa.CorePlugin.Elements.Shader;

public enum ShaderPreset { Aurora, MeshGradient, Starfield, Waves, Plasma, Custom }

internal static class ShaderPresets {
    internal const string Aurora = """
        uniform float uTime;
        uniform float2 uResolution;
        uniform float2 uPointer;
        uniform half4 uPrimary;
        uniform half4 uSecondary;
        uniform half4 uAccent;
        uniform float uScale;

        float hash(float2 p) {
            return fract(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
        }

        float noise(float2 p) {
            float2 i = floor(p);
            float2 f = fract(p);
            float2 u = f * f * (3.0 - 2.0 * f);
            float a = hash(i);
            float b = hash(i + float2(1.0, 0.0));
            float c = hash(i + float2(0.0, 1.0));
            float d = hash(i + float2(1.0, 1.0));
            return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
        }

        half4 main(float2 fragCoord) {
            float2 res = max(uResolution, float2(1.0, 1.0));
            float2 uv = fragCoord / res;
            float aspect = res.x / res.y;
            float2 p = float2((uv.x - 0.5) * aspect, 0.5 - uv.y) * max(uScale, 0.2);
            p += (uPointer - 0.5) * float2(0.22, -0.14);

            half3 skyBottom = mix(uPrimary.rgb * half(0.18), half3(0.03, 0.05, 0.11), half(0.65));
            half3 skyTop = half3(0.01, 0.02, 0.06);
            half3 col = mix(skyBottom, skyTop, half(clamp(uv.y * 1.1, 0.0, 1.0)));

            for (int i = 0; i < 4; i++) {
                float fi = float(i);
                float speed = uTime * (0.18 + fi * 0.05);
                float wave = sin(p.x * (2.2 + fi * 0.7) + speed + fi * 1.3) * 0.14;
                wave += (noise(float2(p.x * 2.4 + speed * 0.6, fi * 3.1 + uTime * 0.08)) - 0.5) * 0.24;
                float bandY = -0.12 + fi * 0.08 + wave;
                float dist = abs(p.y - bandY);
                float glow = exp(-dist * (9.5 - fi * 1.1));
                float curtain = smoothstep(-0.3, 0.45, p.y - bandY + 0.25);
                half3 bandCol = mix(uAccent.rgb, uSecondary.rgb, half(clamp(fi / 3.0 + uv.x * 0.3, 0.0, 1.0)));
                col += bandCol * half(glow * curtain * (0.48 - fi * 0.07));
            }

            float horizonGlow = exp(-abs(uv.y - 0.85) * 5.0) * 0.22;
            col += uPrimary.rgb * half(horizonGlow);
            return half4(clamp(col, half3(0.0), half3(1.0)), 1.0);
        }
        """;

    internal const string MeshGradient = """
        uniform float uTime;
        uniform float2 uResolution;
        uniform float2 uPointer;
        uniform half4 uPrimary;
        uniform half4 uSecondary;
        uniform half4 uAccent;
        uniform float uScale;

        half4 main(float2 fragCoord) {
            float2 res = max(uResolution, float2(1.0, 1.0));
            float2 uv = fragCoord / res;
            float t = uTime * 0.35;
            float s = max(uScale, 0.2);

            float2 c1 = float2(0.28 + 0.18 * sin(t * 0.9), 0.30 + 0.16 * cos(t * 1.1));
            float2 c2 = float2(0.72 + 0.18 * cos(t * 0.8), 0.38 + 0.20 * sin(t * 0.7));
            float2 c3 = float2(0.50 + 0.22 * sin(t * 0.6 + 2.0), 0.72 + 0.16 * cos(t * 1.2));
            float2 c4 = mix(float2(0.5, 0.5), uPointer, 0.55);

            float w1 = exp(-dot(uv - c1, uv - c1) * 4.2 * s);
            float w2 = exp(-dot(uv - c2, uv - c2) * 4.0 * s);
            float w3 = exp(-dot(uv - c3, uv - c3) * 4.4 * s);
            float w4 = exp(-dot(uv - c4, uv - c4) * 5.5 * s);
            float baseW = 0.25;

            half3 baseCol = mix(uPrimary.rgb, uSecondary.rgb, half(0.5)) * half(0.28);
            half3 sum = baseCol * half(baseW)
                + uPrimary.rgb * half(w1)
                + uSecondary.rgb * half(w2)
                + uAccent.rgb * half(w3)
                + mix(uAccent.rgb, half3(1.0), half(0.35)) * half(w4 * 0.75);
            float total = baseW + w1 + w2 + w3 + w4 * 0.75;
            half3 col = sum / half(max(total, 0.001));

            float grain = fract(sin(dot(fragCoord, float2(12.9898, 78.233))) * 43758.5453) - 0.5;
            col += half3(grain * 0.015);
            return half4(clamp(col, half3(0.0), half3(1.0)), 1.0);
        }
        """;

    internal const string Starfield = """
        uniform float uTime;
        uniform float2 uResolution;
        uniform float2 uPointer;
        uniform half4 uPrimary;
        uniform half4 uSecondary;
        uniform half4 uAccent;
        uniform float uScale;

        float2 hash22(float2 p) {
            float3 p3 = fract(float3(p.x, p.y, p.x) * float3(0.1031, 0.1030, 0.0973));
            p3 += dot(p3, p3.yzx + 33.33);
            return fract((p3.xx + p3.yz) * p3.zy);
        }

        half4 main(float2 fragCoord) {
            float2 res = max(uResolution, float2(1.0, 1.0));
            float2 uv = (fragCoord - 0.5 * res) / min(res.x, res.y);
            float2 ptr = uPointer - 0.5;

            half3 col = mix(uPrimary.rgb * half(0.12), uSecondary.rgb * half(0.16), half(clamp(uv.y + 0.5, 0.0, 1.0)));
            col += half3(0.01, 0.015, 0.035);

            float nebula = exp(-dot(uv - ptr * 0.3, uv - ptr * 0.3) * 2.2);
            col += mix(uPrimary.rgb, uAccent.rgb, half(0.4)) * half(nebula * 0.18);

            for (int layer = 0; layer < 3; layer++) {
                float fl = float(layer + 1);
                float gridScale = (8.0 + fl * 7.0) * max(uScale, 0.2);
                float2 st = uv * gridScale + ptr * (fl * 1.4) + float2(uTime * 0.12 * fl, uTime * 0.05 * fl);
                float2 id = floor(st);
                float2 gv = fract(st) - 0.5;

                float2 rnd = hash22(id + fl * 19.7);
                float2 offset = (rnd - 0.5) * 0.72;
                float d = length(gv - offset);
                float size = 0.028 + rnd.x * 0.032;
                float star = smoothstep(size, 0.0, d);
                float twinkle = 0.65 + 0.35 * sin(uTime * (1.8 + rnd.y * 3.0) + rnd.x * 6.283);

                half3 starTint = mix(half3(1.0), mix(uAccent.rgb, uSecondary.rgb, half(rnd.y)), half(0.55));
                col += starTint * half(star * twinkle * (0.45 + 0.2 * fl));
            }

            return half4(clamp(col, half3(0.0), half3(1.0)), 1.0);
        }
        """;

    internal const string Waves = """
        uniform float uTime;
        uniform float2 uResolution;
        uniform float2 uPointer;
        uniform half4 uPrimary;
        uniform half4 uSecondary;
        uniform half4 uAccent;
        uniform float uScale;

        half4 main(float2 fragCoord) {
            float2 res = max(uResolution, float2(1.0, 1.0));
            float2 uv = fragCoord / res;
            float s = max(uScale, 0.2);
            float2 p = uv - 0.5;
            p.x *= res.x / res.y;

            half3 col = mix(uPrimary.rgb * half(0.15), uSecondary.rgb * half(0.12), half(uv.y));
            col += half3(0.015, 0.02, 0.04);

            float pointerPull = (uPointer.y - 0.5) * 0.18;
            for (int i = 0; i < 6; i++) {
                float fi = float(i);
                float freq = (2.0 + fi * 0.45) * s;
                float phase = uTime * (0.45 + fi * 0.09) + fi * 0.9 + (uPointer.x - 0.5) * 1.6;
                float y = (fi - 2.5) * 0.075 + pointerPull * (1.0 - fi * 0.1)
                    + sin(p.x * freq + phase) * 0.09
                    + cos(p.x * freq * 1.7 - phase * 0.7) * 0.035;
                float dist = abs(p.y - y);
                float line = smoothstep(0.012, 0.001, dist);
                float halo = exp(-dist * 18.0) * 0.28;
                half3 tint = mix(uPrimary.rgb, mix(uSecondary.rgb, uAccent.rgb, half(fi / 5.0)), half(0.65));
                col += tint * half(line * 0.55 + halo);
            }

            return half4(clamp(col, half3(0.0), half3(1.0)), 1.0);
        }
        """;

    internal const string Plasma = """
        uniform float uTime;
        uniform float2 uResolution;
        uniform float2 uPointer;
        uniform half4 uPrimary;
        uniform half4 uSecondary;
        uniform half4 uAccent;
        uniform float uScale;

        half4 main(float2 fragCoord) {
            float2 res = max(uResolution, float2(1.0, 1.0));
            float2 uv = fragCoord / res;
            float2 p = (uv - 0.5) * float2(res.x / res.y, 1.0) * 3.0 * max(uScale, 0.2);
            p += (uPointer - 0.5) * 0.9;

            float t = uTime * 0.6;
            float v = sin(p.x + t);
            v += sin(p.y + t * 0.8);
            v += sin((p.x + p.y + t) * 0.7);
            float cx = p.x + 0.5 * sin(t * 0.5);
            float cy = p.y + 0.5 * cos(t * 0.35);
            v += sin(sqrt(cx * cx + cy * cy + 1.0) + t);
            v *= 0.25;

            float k1 = 0.5 + 0.5 * sin(v * 3.14159);
            float k2 = 0.5 + 0.5 * cos(v * 3.14159 + 1.2);
            half3 col = mix(uPrimary.rgb, uSecondary.rgb, half(k1));
            col = mix(col, uAccent.rgb, half(k2 * 0.55));
            col *= half(0.75 + 0.25 * sin(v * 6.283));
            return half4(clamp(col, half3(0.0), half3(1.0)), 1.0);
        }
        """;

    internal static string GetCode(ShaderPreset preset, string? customCode) => preset switch {
        ShaderPreset.Aurora => Aurora,
        ShaderPreset.MeshGradient => MeshGradient,
        ShaderPreset.Starfield => Starfield,
        ShaderPreset.Waves => Waves,
        ShaderPreset.Plasma => Plasma,
        ShaderPreset.Custom => string.IsNullOrWhiteSpace(customCode) ? Aurora : customCode,
        _ => Aurora
    };
}
