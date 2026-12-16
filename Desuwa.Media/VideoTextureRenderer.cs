using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Desuwa.Media;

// All calls are on the playback owner. The decoder, copy and compositor use
// the pool's immediate context; no CPU readback or upload is needed.
internal sealed class VideoTextureRenderer : IDisposable {
    readonly ID3D11Device _device;
    readonly ID3D11DeviceContext _context;
    readonly ID3D11VertexShader? _vertex;
    readonly ID3D11PixelShader? _pixel;
    readonly ID3D11SamplerState? _sampler;
    readonly ID3D11Buffer? _constants;
    ID3D11Texture2D? _video, _alpha;
    ID3D11ShaderResourceView? _luma, _chroma, _mask;
    ID3D11ShaderResourceView? _unused;

    internal readonly record struct Region(nint Texture, int Slice, int X, int Y, int Width, int Height);

    [StructLayout(LayoutKind.Sequential)]
    struct Constants {
        public Vector4 Extent;
        public Vector4 Crop;
        public Vector4 MaskExtent;
        public Vector4 MaskCrop;
        public Vector4 Ranges;
        public Vector4 Options;
    }

    internal VideoTextureRenderer(nint device) {
        Marshal.AddRef(device);
        _device = new ID3D11Device(device);
        _context = _device.ImmediateContext;
        try {
            _vertex = _device.CreateVertexShader(Compile("Vertex", "vs_5_0"));
            _pixel = _device.CreatePixelShader(Compile("Pixel", "ps_5_0"));
            _sampler = _device.CreateSamplerState(new SamplerDescription(Filter.MinMagLinearMipPoint,
                TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
            _constants = _device.CreateBuffer(96, BindFlags.ConstantBuffer);
        } catch {
            Dispose();
            throw;
        }
    }

    internal void Draw(Region color, Region? alpha, nint output, int rotation,
        float black, float white, float chromaCenter, float chromaSpan, float kr, float kb) {
        var colorExtent = Copy(color, false, ref _video, ref _luma, ref _chroma);
        var maskExtent = alpha is { } mask ? Copy(mask, true, ref _alpha, ref _mask, ref _unused) : default;

        Marshal.AddRef(output);
        using var target = new ID3D11Texture2D(output);
        using var rtv = _device.CreateRenderTargetView(target);
        var size = target.Description;
        var args = new Constants {
            Extent = colorExtent,
            Crop = new Vector4(color.X, color.Y, 0, 0),
            MaskExtent = maskExtent,
            MaskCrop = alpha is { } region ? new Vector4(region.X, region.Y, 0, 0) : default,
            Ranges = new Vector4(black, 1f / (white - black), chromaCenter, 1f / chromaSpan),
            Options = new Vector4(kr, kb, rotation, alpha.HasValue ? 1 : 0)
        };
        _context.UpdateSubresource(in args, _constants!);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.VSSetShader(_vertex);
        _context.PSSetShader(_pixel);
        _context.PSSetSampler(0, _sampler);
        _context.PSSetConstantBuffer(0, _constants);
        _context.PSSetShaderResource(0, _luma!);
        _context.PSSetShaderResource(1, _chroma!);
        if (alpha.HasValue)
            _context.PSSetShaderResource(2, _mask!);
        _context.RSSetViewport(0, 0, (float)size.Width, (float)size.Height);
        _context.OMSetRenderTargets(rtv);
        try {
            _context.Draw(3, 0);
        } finally {
            _context.UnsetRenderTargets();
            _context.PSUnsetShaderResources(0, 3);
        }
    }

    Vector4 Copy(Region region, bool mask, ref ID3D11Texture2D? copy,
        ref ID3D11ShaderResourceView? luma, ref ID3D11ShaderResourceView? chroma) {
        Marshal.AddRef(region.Texture);
        using var decoded = new ID3D11Texture2D(region.Texture);
        var desc = decoded.Description;
        if (desc.Format != Format.NV12 && (mask || desc.Format != Format.P010))
            throw new NotSupportedException($"unsupported D3D11 video texture format: {desc.Format}");
        if (region.Width <= 0 || region.Height <= 0 || region.X < 0 || region.Y < 0 ||
            region.X + region.Width > desc.Width || region.Y + region.Height > desc.Height ||
            (uint)region.Slice >= desc.ArraySize)
            throw new ArgumentException("Invalid decoded video crop or slice.");
        if (copy == null || copy.Description is var current && (current.Width != desc.Width ||
            current.Height != desc.Height || current.Format != desc.Format)) {
            ReleaseInput(ref copy, ref luma, ref chroma);
            var bit8 = desc.Format == Format.NV12;
            copy = _device.CreateTexture2D(new Texture2DDescription(desc.Format, desc.Width,
                desc.Height, mipLevels: 1, bindFlags: BindFlags.ShaderResource));
            try {
                luma = View(copy, bit8 ? Format.R8_UNorm : Format.R16_UNorm);
                if (!mask)
                    chroma = View(copy, bit8 ? Format.R8G8_UNorm : Format.R16G16_UNorm);
            } catch {
                ReleaseInput(ref copy, ref luma, ref chroma);
                throw;
            }
        }
        _context.CopySubresourceRegion(copy, 0, 0, 0, 0, decoded, (uint)region.Slice * desc.MipLevels);
        return new Vector4(desc.Width, desc.Height, region.Width, region.Height);
    }

    ID3D11ShaderResourceView View(ID3D11Texture2D texture, Format format) =>
        _device.CreateShaderResourceView(texture,
            new ShaderResourceViewDescription(texture, ShaderResourceViewDimension.Texture2D, format, mipLevels: 1));

    static void ReleaseInput(ref ID3D11Texture2D? texture, ref ID3D11ShaderResourceView? luma,
        ref ID3D11ShaderResourceView? chroma) {
        chroma?.Dispose();
        luma?.Dispose();
        texture?.Dispose();
        chroma = luma = null;
        texture = null;
    }

    public void Dispose() {
        ReleaseInput(ref _video, ref _luma, ref _chroma);
        ReleaseInput(ref _alpha, ref _mask, ref _unused);
        _constants?.Dispose();
        _sampler?.Dispose();
        _pixel?.Dispose();
        _vertex?.Dispose();
        _context.Dispose();
        _device.Dispose();
    }

    static byte[] Compile(string entry, string profile) {
        var source = Encoding.ASCII.GetBytes(Shader);
        int result = D3DCompile(source, (nuint)source.Length, 0, 0, 0, entry, profile, 1u << 15, 0, out var code, out var errors);
        using var diagnostics = errors == 0 ? null : new Blob(errors);
        using var bytecode = code == 0 ? null : new Blob(code);
        if (result < 0)
            throw new InvalidOperationException((diagnostics is null ? null : Marshal.PtrToStringAnsi(diagnostics.BufferPointer))
                ?? $"D3DCompile({entry}) failed (0x{result:X8}).");
        var data = new byte[checked((int)(nuint)bytecode!.BufferSize)];
        Marshal.Copy(bytecode.BufferPointer, data, 0, data.Length);
        return data;
    }

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
    static extern int D3DCompile(byte[] source, nuint length, nint sourceName, nint defines, nint include,
        string entry, string target, uint flags1, uint flags2, out nint code, out nint errors);

    const string Shader = """
        Texture2D<float> Luma : register(t0);
        Texture2D<float2> Chroma : register(t1);
        Texture2D<float> Alpha : register(t2);
        SamplerState LinearClamp : register(s0);
        cbuffer Parameters : register(b0) {
            float4 Extent; // padded texture xy, picture width/height in luma texels
            float4 Crop;
            float4 MaskExtent;
            float4 MaskCrop;
            float4 Range;  // luma black/scale, chroma center/scale
            float4 Opt;    // Kr/Kb, clockwise degrees, alpha flag
        };
        struct Fragment {
            float4 Position : SV_Position;
            float2 UV : TEXCOORD0;
        };
        Fragment Vertex(uint index : SV_VertexID) {
            float2 corners[3] = {float2(0, 0), float2(2, 0), float2(0, 2)};
            Fragment f;
            f.UV = corners[index];
            f.Position = float4(2 * f.UV.x - 1, 1 - 2 * f.UV.y, 0, 1);
            return f;
        }
        float2 PictureUV(float2 p) {
            if (Opt.z == 90)  return float2(p.y, 1 - p.x);
            if (Opt.z == 180) return 1 - p;
            if (Opt.z == 270) return float2(1 - p.y, p.x);
            return p;
        }
        float2 PlaneUV(float2 pictureUV, float4 extent, float2 origin, float inset) {
            // Align sample bounds to luma (.5) or 4:2:0 chroma (1) texel centers.
            float2 first = ceil((origin - inset) / (2 * inset)) * (2 * inset) + inset;
            float2 last = floor((origin + extent.zw - inset) / (2 * inset)) * (2 * inset) + inset;
            return clamp(origin + pictureUV * extent.zw, min(first, last), last) / extent.xy;
        }
        float4 Pixel(Fragment f) : SV_Target {
            float2 p = PictureUV(f.UV);
            float y = (Luma.Sample(LinearClamp, PlaneUV(p, Extent, Crop.xy, 0.5)) - Range.x) * Range.y;
            float2 uv = (Chroma.Sample(LinearClamp, PlaneUV(p, Extent, Crop.xy, 1)) - Range.z) * Range.w;
            float r = y + 2 * (1 - Opt.x) * uv.y;
            float b = y + 2 * (1 - Opt.y) * uv.x;
            float g = (y - Opt.x * r - Opt.y * b) / (1 - Opt.x - Opt.y);
            float a = Opt.w == 0 ? 1 :
                Alpha.Sample(LinearClamp, PlaneUV(p, MaskExtent, MaskCrop.xy, 0.5));
            return float4(saturate(float3(r, g, b)) * a, a);
        }
        """;
}
