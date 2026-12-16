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
    ID3D11Texture2D? _video;
    ID3D11ShaderResourceView? _luma, _chroma;

    [StructLayout(LayoutKind.Sequential)]
    struct Constants {
        public Vector4 Extent;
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
            _constants = _device.CreateBuffer(48, BindFlags.ConstantBuffer);
        } catch {
            Dispose();
            throw;
        }
    }

    internal void Draw(nint input, int arraySlice, nint output, int frameW, int frameH,
        int rotation, bool packedAlpha, float black, float white, float chromaCenter, float chromaSpan,
        float kr, float kb) {
        Marshal.AddRef(input);
        using var decoded = new ID3D11Texture2D(input);
        var desc = decoded.Description;
        if (desc.Format is not (Format.NV12 or Format.P010))
            throw new NotSupportedException($"unsupported D3D11 video texture format: {desc.Format}");
        if (frameW <= 0 || frameH <= 0 || frameW > desc.Width || frameH > desc.Height ||
            (uint)arraySlice >= desc.ArraySize || packedAlpha && frameW % 4 != 0)
            throw new ArgumentException("Invalid decoded video extent, slice, or packed-alpha boundary.");
        Prepare(desc);
        uint subresource = (uint)arraySlice * desc.MipLevels;
        _context.CopySubresourceRegion(_video!, 0, 0, 0, 0, decoded, subresource);

        Marshal.AddRef(output);
        using var target = new ID3D11Texture2D(output);
        using var rtv = _device.CreateRenderTargetView(target);
        var size = target.Description;
        var args = new Constants {
            Extent = new Vector4(desc.Width, desc.Height, packedAlpha ? frameW / 2 : frameW, frameH),
            Ranges = new Vector4(black, 1f / (white - black), chromaCenter, 1f / chromaSpan),
            Options = new Vector4(kr, kb, rotation, packedAlpha ? 1 : 0)
        };
        _context.UpdateSubresource(in args, _constants!);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.VSSetShader(_vertex);
        _context.PSSetShader(_pixel);
        _context.PSSetSampler(0, _sampler);
        _context.PSSetConstantBuffer(0, _constants);
        _context.PSSetShaderResource(0, _luma!);
        _context.PSSetShaderResource(1, _chroma!);
        _context.RSSetViewport(0, 0, (float)size.Width, (float)size.Height);
        _context.OMSetRenderTargets(rtv);
        try {
            _context.Draw(3, 0);
        } finally {
            _context.UnsetRenderTargets();
            _context.PSUnsetShaderResources(0, 2);
        }
    }

    void Prepare(Texture2DDescription decoded) {
        if (_video is { } old && old.Description is var current && current.Width == decoded.Width &&
            current.Height == decoded.Height && current.Format == decoded.Format)
            return;
        ReleaseInput();
        var bit8 = decoded.Format == Format.NV12;
        _video = _device.CreateTexture2D(new Texture2DDescription(decoded.Format, decoded.Width,
            decoded.Height, mipLevels: 1, bindFlags: BindFlags.ShaderResource));
        try {
            _luma = View(_video, bit8 ? Format.R8_UNorm : Format.R16_UNorm);
            _chroma = View(_video, bit8 ? Format.R8G8_UNorm : Format.R16G16_UNorm);
        } catch {
            ReleaseInput();
            throw;
        }
    }

    ID3D11ShaderResourceView View(ID3D11Texture2D texture, Format format) =>
        _device.CreateShaderResourceView(texture,
            new ShaderResourceViewDescription(texture, ShaderResourceViewDimension.Texture2D, format, mipLevels: 1));

    void ReleaseInput() {
        _chroma?.Dispose();
        _luma?.Dispose();
        _video?.Dispose();
        _chroma = _luma = null;
        _video = null;
    }

    public void Dispose() {
        ReleaseInput();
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
        SamplerState LinearClamp : register(s0);
        cbuffer Parameters : register(b0) {
            float4 Extent; // padded texture xy, picture width/height in luma texels
            float4 Range;  // luma black/scale, chroma center/scale
            float4 Opt;    // Kr/Kb, clockwise degrees, packed-alpha flag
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
        float2 PlaneUV(float2 pictureTexel, float xOrigin, float inset) {
            // Clamp bilinear sampling to texel centers inside the picture. Chroma
            // texels cover 2x2 luma pixels, including at the alpha seam.
            float2 edge = min(float2(inset, inset), Extent.zw * 0.5);
            return (clamp(pictureTexel, edge, Extent.zw - edge) + float2(xOrigin, 0)) / Extent.xy;
        }
        float4 Pixel(Fragment f) : SV_Target {
            float2 texel = PictureUV(f.UV) * Extent.zw;
            float y = (Luma.Sample(LinearClamp, PlaneUV(texel, 0, 0.5)) - Range.x) * Range.y;
            float2 uv = (Chroma.Sample(LinearClamp, PlaneUV(texel, 0, 1)) - Range.z) * Range.w;
            float r = y + 2 * (1 - Opt.x) * uv.y;
            float b = y + 2 * (1 - Opt.y) * uv.x;
            float g = (y - Opt.x * r - Opt.y * b) / (1 - Opt.x - Opt.y);
            float a = Opt.w == 0 ? 1 :
                saturate((Luma.Sample(LinearClamp, PlaneUV(texel, Extent.z, 0.5)) - Range.x) * Range.y);
            return float4(saturate(float3(r, g, b)) * a, a);
        }
        """;
}
