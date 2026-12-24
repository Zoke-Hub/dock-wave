// Dock Wave · draws the looks with Direct3D 11, straight on the graphics chip (MetalRenderer.swift's engine on
// Windows). Canvas.cs records each frame's shapes; this file turns them into GPU passes: one half-size pass per glass
// picture, then the main pass, 4× multisampled for smooth edges, then one last pass that averages the 2× drawing
// down into the window (on the Mac the layer's linear minification filter does that last step).
// Needs: Canvas.cs (the recorded shapes), Direct3D 11. Gives: GpuEngine, Targets (used by LooksSurface.cs).
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace DockWave.Render;

static class Shaders
{
    // The Metal shaders in HLSL, line for line. Compiled at run time by d3dcompiler_47.dll (part of Windows).
    public const string Looks = """
        struct Paint { float4 inv0; float4 inv1; float4 geom; float4 color; float4 extra; };
        struct Clip { float4 inv0; float4 inv1; float4 rect; float4 radius; };
        cbuffer View : register(b0) { float2 vp; float2 viewPad; };
        StructuredBuffer<Paint> paints : register(t0);
        StructuredBuffer<Clip> clips : register(t1);
        StructuredBuffer<float4> stops : register(t2);
        StructuredBuffer<float> offs : register(t3);
        Texture2D<float4> tex : register(t4);
        SamplerState smp : register(s0);
        struct VIn { float2 pos : POSITION; uint paint : PAINT; uint clipA : CLIPA; uint clipB : CLIPB; float alpha : ALPHA; };
        struct VOut { float4 position : SV_Position; float2 dev : DEV; nointerpolation uint paint : PAINT;
                      nointerpolation uint clipA : CLIPA; nointerpolation uint clipB : CLIPB; float alpha : ALPHA; };

        VOut vmain(VIn x) {
            VOut o; float2 p = x.pos;
            o.position = float4(p.x / vp.x * 2.0 - 1.0, 1.0 - p.y / vp.y * 2.0, 0.0, 1.0);
            o.dev = p; o.paint = x.paint; o.clipA = x.clipA; o.clipB = x.clipB; o.alpha = x.alpha;
            return o;
        }
        float2 toUser(float4 i0, float4 i1, float2 d) { return float2(i0.x * d.x + i0.z * d.y + i1.x, i0.y * d.x + i0.w * d.y + i1.y); }
        float clipCov(Clip c, float2 d) {
            float2 u = toUser(c.inv0, c.inv1, d);
            float2 h = c.rect.zw * 0.5; float2 ctr = c.rect.xy + h; float r = c.radius.x;
            float2 q = abs(u - ctr) - (h - r);
            float sd = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
            float aa = max(1e-4, 0.7071 * length(float2(length(c.inv0.xy), length(c.inv0.zw))));   // user units per pixel
            return clamp(0.5 - sd / aa, 0.0, 1.0);
        }
        float4 lookup(float t, uint s0, uint n) {
            if (n == 0) return float4(0.0, 0.0, 0.0, 0.0);
            if (t <= offs[s0]) return stops[s0];
            [loop] for (uint i = 1; i < n; i++) {
                float o1 = offs[s0 + i];
                if (t <= o1) { float o0 = offs[s0 + i - 1]; float f = o1 > o0 ? (t - o0) / (o1 - o0) : 1.0; return lerp(stops[s0 + i - 1], stops[s0 + i], f); }
            }
            return stops[s0 + n - 1];
        }
        float4 fmain(VOut i) : SV_Target {
            Paint p = paints[i.paint];
            float4 col;
            uint type = (uint)(p.inv1.z + 0.5), n = (uint)(p.inv1.w + 0.5), s0 = (uint)(p.extra.x + 0.5);
            if (type == 0) { col = p.color; }
            else if (type == 3) { col = tex.SampleLevel(smp, i.dev * p.geom.xy, 0); }
            else {
                float2 u = toUser(p.inv0, p.inv1, i.dev);
                float t;
                if (type == 1) {
                    float2 a = p.geom.xy, d = p.geom.zw - p.geom.xy; float dd = dot(d, d);
                    if (dd < 1e-12) return float4(0.0, 0.0, 0.0, 0.0);
                    t = dot(u - a, d) / dd;
                } else {
                    if (p.geom.w <= 0.0) return float4(0.0, 0.0, 0.0, 0.0);
                    t = length(u - p.geom.xy) / p.geom.w;
                }
                col = lookup(clamp(t, 0.0, 1.0), s0, n);
            }
            float cov = i.alpha;
            if (i.clipA != 0) cov *= clipCov(clips[i.clipA], i.dev);
            if (i.clipB != 0) cov *= clipCov(clips[i.clipB], i.dev);
            return col * cov;
        }
        """;

    // The last step: the 2× drawing averaged down to the window's pixels. Each window pixel's centre falls exactly
    // between four drawn pixels, so the linear sample is their average (what the Mac layer's linear minification
    // gives). The layer opacity (s.alpha) is applied here too: premultiplied colour times the opacity, the same sum
    // the compositor does, without a DirectComposition commit every frame.
    public const string Down = """
        cbuffer Present : register(b0) { float2 dst; float opacity; float presentPad; };
        Texture2D<float4> full : register(t0);
        SamplerState lin : register(s0);
        float4 vfull(uint vid : SV_VertexID) : SV_Position {
            float2 p = float2((vid << 1) & 2, vid & 2);
            return float4(p * 2.0 - 1.0, 0.0, 1.0);
        }
        float4 fdown(float4 pos : SV_Position) : SV_Target { return full.SampleLevel(lin, pos.xy / dst, 0) * opacity; }
        """;
}

/// Reusable render targets of one size: a 4× multisampled colour and stencil, resolved into `Resolve`.
public sealed class Targets : IDisposable
{
    public readonly int W, H;
    public readonly ID3D11Texture2D Msaa, Stencil, Resolve;
    public readonly ID3D11RenderTargetView Rtv;
    public readonly ID3D11DepthStencilView Dsv;
    public readonly ID3D11ShaderResourceView ResolveSrv;
    public Targets(ID3D11Device dev, int w, int h, int samples)
    {
        W = Math.Max(1, w); H = Math.Max(1, h);
        Msaa = dev.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)W, (uint)H, 1, 1, BindFlags.RenderTarget, ResourceUsage.Default, CpuAccessFlags.None, (uint)samples, 0, ResourceOptionFlags.None));
        Stencil = dev.CreateTexture2D(new Texture2DDescription(Format.D24_UNorm_S8_UInt, (uint)W, (uint)H, 1, 1, BindFlags.DepthStencil, ResourceUsage.Default, CpuAccessFlags.None, (uint)samples, 0, ResourceOptionFlags.None));
        Resolve = dev.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)W, (uint)H, 1, 1, BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None));
        Rtv = dev.CreateRenderTargetView(Msaa, null);
        Dsv = dev.CreateDepthStencilView(Stencil, null);
        ResolveSrv = dev.CreateShaderResourceView(Resolve, null);
    }
    public void Dispose() { ResolveSrv.Dispose(); Dsv.Dispose(); Rtv.Dispose(); Resolve.Dispose(); Stencil.Dispose(); Msaa.Dispose(); }
}

/// A buffer the CPU rewrites every frame (vertices, or a structured buffer the pixel shader reads), grown as needed.
sealed class DynBuffer : IDisposable
{
    readonly ID3D11Device dev; readonly int stride; readonly bool structured;
    public ID3D11Buffer? Buf; public ID3D11ShaderResourceView? Srv; int capacity;
    public DynBuffer(ID3D11Device dev, int stride, bool structured) { this.dev = dev; this.stride = stride; this.structured = structured; }
    void Ensure(int n)
    {
        if (Buf != null && capacity >= n) return;
        Srv?.Dispose(); Buf?.Dispose();
        capacity = Math.Max(n, Math.Max(capacity * 2, 256));
        Buf = dev.CreateBuffer((uint)(capacity * stride), structured ? BindFlags.ShaderResource : BindFlags.VertexBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write,
                               structured ? ResourceOptionFlags.BufferStructured : ResourceOptionFlags.None, structured ? (uint)stride : 0);
        if (structured) Srv = dev.CreateShaderResourceView(Buf, new ShaderResourceViewDescription(Buf, Format.Unknown, 0, (uint)capacity, BufferExtendedShaderResourceViewFlags.None));
    }
    /// Maps the buffer for `count` items (old contents discarded); write them, then call End.
    public unsafe Span<T> Begin<T>(ID3D11DeviceContext ctx, int count) where T : unmanaged
    {
        Ensure(Math.Max(1, count));
        var ms = ctx.Map(Buf!, MapMode.WriteDiscard, MapFlags.None);
        return new Span<T>((void*)ms.DataPointer, capacity);
    }
    public void End(ID3D11DeviceContext ctx) => ctx.Unmap(Buf!);
    public void Upload<T>(ID3D11DeviceContext ctx, ReadOnlySpan<T> data, T fill) where T : unmanaged
    {
        var dst = Begin<T>(ctx, data.Length);
        if (data.Length == 0) dst[0] = fill; else data.CopyTo(dst);
        End(ctx);
    }
    public void Dispose() { Srv?.Dispose(); Buf?.Dispose(); Srv = null; Buf = null; }
}

/// The GPU, its compiled shaders and the fixed drawing states, shared by every surface (MetalEngine.shared).
public sealed class GpuEngine : IDisposable
{
    static GpuEngine? shared; static long lastTry; static bool tried;
    /// Why the GPU path could not start (MetalEngine.failure); null when it started.
    public static string? StartFailure { get; private set; }
    /// The one device every surface draws with. Null while it can't start (tried again every 2 s, not every frame).
    public static GpuEngine? Shared
    {
        get
        {
            if (shared != null) return shared;
            long now = Environment.TickCount64;
            if (tried && now - lastTry < 2000) return null;
            tried = true; lastTry = now;
            try { shared = new GpuEngine(); StartFailure = null; }
            catch (Exception e) { StartFailure = "Direct3D 11 could not start: " + e.Message; }
            return shared;
        }
    }
    /// The device was lost (driver update or reset, GPU removed): forget it; the next frame makes a new one.
    public static void Lose(GpuEngine e)
    {
        if (shared == e) { shared = null; tried = false; }
        e.Dispose();
    }

    public const int Samples = 4;
    public readonly ID3D11Device Device;
    public readonly ID3D11DeviceContext Ctx;
    public readonly IDXGIDevice DxgiDevice;
    public readonly IDXGIFactory2 Factory;
    public readonly string AdapterName;
    readonly ID3D11VertexShader vs, vsFull;
    readonly ID3D11PixelShader ps, psDown;
    readonly ID3D11InputLayout layout;
    readonly ID3D11BlendState additive, over, replace;
    readonly ID3D11DepthStencilState noStencil, once;
    readonly ID3D11RasterizerState raster;
    readonly ID3D11SamplerState sampler, linearClamp;
    readonly ID3D11Buffer viewCB, presentCB;
    readonly DynBuffer vertices, paints, clips, stops, offs;
    public bool IsRemoved => Device.DeviceRemovedReason.Failure;

    GpuEngine()
    {
        // no driver worker thread: the looks send a few draws a frame, and a threaded driver (NVIDIA's) spent more time
        // handing them over on its own thread (about 0.6 ms a frame, measured) than drawing them on this one costs
        D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.PreventInternalThreadingOptimizations,
                                new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out var dev, out var ctx).CheckError();
        Device = dev!; Ctx = ctx!;
        DxgiDevice = Device.QueryInterface<IDXGIDevice>();
        using (var adapter = DxgiDevice.GetAdapter())
        {
            AdapterName = adapter.Description.Description;
            Factory = adapter.GetParent<IDXGIFactory2>();
        }
        var vsCode = Compiler.Compile(Shaders.Looks, "vmain", "looks.hlsl", "vs_5_0", ShaderFlags.OptimizationLevel3, EffectFlags.None);
        var psCode = Compiler.Compile(Shaders.Looks, "fmain", "looks.hlsl", "ps_5_0", ShaderFlags.OptimizationLevel3, EffectFlags.None);
        var vfCode = Compiler.Compile(Shaders.Down, "vfull", "down.hlsl", "vs_5_0", ShaderFlags.OptimizationLevel3, EffectFlags.None);
        var pdCode = Compiler.Compile(Shaders.Down, "fdown", "down.hlsl", "ps_5_0", ShaderFlags.OptimizationLevel3, EffectFlags.None);
        vs = Device.CreateVertexShader(vsCode.Span, null);
        ps = Device.CreatePixelShader(psCode.Span, null);
        vsFull = Device.CreateVertexShader(vfCode.Span, null);
        psDown = Device.CreatePixelShader(pdCode.Span, null);
        layout = Device.CreateInputLayout(new[]
        {
            new InputElementDescription("POSITION", 0, Format.R32G32_Float, 0, 0),
            new InputElementDescription("PAINT", 0, Format.R32_UInt, 8, 0),
            new InputElementDescription("CLIPA", 0, Format.R32_UInt, 12, 0),
            new InputElementDescription("CLIPB", 0, Format.R32_UInt, 16, 0),
            new InputElementDescription("ALPHA", 0, Format.R32_Float, 20, 0),
        }, vsCode.Span);
        // premultiplied colour: "lighter" adds the light, the rest paints over
        BlendDescription BlendOf(bool add)
        {
            var d = new BlendDescription();
            d.RenderTarget[0] = new RenderTargetBlendDescription
            {
                BlendEnable = true,
                SourceBlend = Blend.One, DestinationBlend = add ? Blend.One : Blend.InverseSourceAlpha, BlendOperation = BlendOperation.Add,
                SourceBlendAlpha = Blend.One, DestinationBlendAlpha = add ? Blend.One : Blend.InverseSourceAlpha, BlendOperationAlpha = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteEnable.All,
            };
            return d;
        }
        additive = Device.CreateBlendState(BlendOf(true));
        over = Device.CreateBlendState(BlendOf(false));
        replace = Device.CreateBlendState(BlendDescription.Opaque);
        var keep = new DepthStencilOperationDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonFunction.Always);
        noStencil = Device.CreateDepthStencilState(new DepthStencilDescription
        {
            DepthEnable = false, DepthWriteMask = DepthWriteMask.Zero, DepthFunc = ComparisonFunction.Always,
            StencilEnable = false, StencilReadMask = 0xFF, StencilWriteMask = 0xFF, FrontFace = keep, BackFace = keep,
        });
        // a shape paints each pixel once, then marks it
        var mark = new DepthStencilOperationDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Replace, ComparisonFunction.NotEqual);
        once = Device.CreateDepthStencilState(new DepthStencilDescription
        {
            DepthEnable = false, DepthWriteMask = DepthWriteMask.Zero, DepthFunc = ComparisonFunction.Always,
            StencilEnable = true, StencilReadMask = 0xFF, StencilWriteMask = 0xFF, FrontFace = mark, BackFace = mark,
        });
        raster = Device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid) { DepthClipEnable = true, MultisampleEnable = true });
        // the glass picture: linear, and transparent outside it (Metal's clampToZero)
        sampler = Device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Border, AddressV = TextureAddressMode.Border, AddressW = TextureAddressMode.Border,
            BorderColor = new Color4(0, 0, 0, 0), ComparisonFunc = ComparisonFunction.Never, MaxAnisotropy = 1, MinLOD = 0, MaxLOD = float.MaxValue,
        });
        linearClamp = Device.CreateSamplerState(SamplerDescription.LinearClamp);
        viewCB = Device.CreateBuffer(16, BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write, ResourceOptionFlags.None, 0);
        presentCB = Device.CreateBuffer(16, BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write, ResourceOptionFlags.None, 0);
        vertices = new DynBuffer(Device, Marshal.SizeOf<GPUVertex>(), false);
        paints = new DynBuffer(Device, Marshal.SizeOf<GPUPaint>(), true);
        clips = new DynBuffer(Device, Marshal.SizeOf<GPUClip>(), true);
        stops = new DynBuffer(Device, 16, true);
        offs = new DynBuffer(Device, 4, true);
    }

    unsafe void SetConstants(ID3D11Buffer cb, float a, float b, float c, float d)
    {
        var ms = Ctx.Map(cb, MapMode.WriteDiscard, MapFlags.None);
        var f = (float*)ms.DataPointer; f[0] = a; f[1] = b; f[2] = c; f[3] = d;
        Ctx.Unmap(cb);
    }

    /// Encodes every pass of a recorded frame: the glass pictures, then the main pass, resolved into `main.Resolve`.
    public void Encode(Canvas canvas, ref Targets? main, List<Targets> glass)
    {
        paints.Upload<GPUPaint>(Ctx, CollectionsMarshal.AsSpan(canvas.Paints), default);
        clips.Upload<GPUClip>(Ctx, CollectionsMarshal.AsSpan(canvas.Clips), default);
        stops.Upload<System.Numerics.Vector4>(Ctx, CollectionsMarshal.AsSpan(canvas.Stops), default);
        offs.Upload<float>(Ctx, CollectionsMarshal.AsSpan(canvas.StopOffsets), 0f);
        // every list's vertices in one buffer, one after another
        int total = canvas.Main.Vertices.Count;
        for (int i = 0; i < canvas.GlassCount; i++) total += canvas.Glass[i].Vertices.Count;
        Span<int> baseOf = stackalloc int[canvas.GlassCount + 1];
        var dst = vertices.Begin<GPUVertex>(Ctx, total);
        int at = 0;
        for (int i = 0; i <= canvas.GlassCount; i++)
        {
            var l = i < canvas.GlassCount ? canvas.Glass[i] : canvas.Main;
            baseOf[i] = at;
            CollectionsMarshal.AsSpan(l.Vertices).CopyTo(dst.Slice(at));
            at += l.Vertices.Count;
        }
        vertices.End(Ctx);

        Ctx.IASetInputLayout(layout);
        Ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        Ctx.IASetVertexBuffer(0, vertices.Buf!, (uint)Marshal.SizeOf<GPUVertex>(), 0);
        Ctx.VSSetShader(vs);
        Ctx.VSSetConstantBuffer(0, viewCB);
        Ctx.PSSetShader(ps);
        Ctx.PSSetShaderResource(0, paints.Srv!); Ctx.PSSetShaderResource(1, clips.Srv!);
        Ctx.PSSetShaderResource(2, stops.Srv!); Ctx.PSSetShaderResource(3, offs.Srv!);
        Ctx.PSSetSampler(0, sampler);
        Ctx.RSSetState(raster);

        void Pass(CanvasList list, Targets t, int baseVertex, List<Targets>? textures)
        {
            Ctx.OMSetRenderTargets(t.Rtv, t.Dsv);
            Ctx.ClearRenderTargetView(t.Rtv, new Color4(0, 0, 0, 0));
            Ctx.ClearDepthStencilView(t.Dsv, DepthStencilClearFlags.Stencil, 1, 0);
            Ctx.RSSetViewport(0, 0, list.Width, list.Height, 0, 1);
            if (list.Vertices.Count > 0)
            {
                SetConstants(viewCB, list.Width, list.Height, 0, 0);
                int bound = -2, blend = -1;
                long stencil = -1;
                foreach (var r in CollectionsMarshal.AsSpan(list.Runs))
                {
                    if (r.Kind == RunKind.StencilClear)
                    {
                        // the stencil's marks ran out: wipe them (the Mac draws a full-screen triangle with reference 0)
                        Ctx.ClearDepthStencilView(t.Dsv, DepthStencilClearFlags.Stencil, 1, 0);
                        continue;
                    }
                    if (r.Count <= 0) continue;
                    // a state is set only when it changes (each run of shapes used to set both again)
                    if (blend != (r.Additive ? 1 : 0)) { blend = r.Additive ? 1 : 0; Ctx.OMSetBlendState(r.Additive ? additive : over); }
                    if (stencil != r.StencilRef)
                    {
                        stencil = r.StencilRef;
                        if (r.StencilRef != 0) Ctx.OMSetDepthStencilState(once, r.StencilRef);
                        else Ctx.OMSetDepthStencilState(noStencil, 0);
                    }
                    if (r.Texture != bound)
                    {
                        bound = r.Texture;
                        if (r.Texture >= 0 && textures != null && r.Texture < textures.Count) Ctx.PSSetShaderResource(4, textures[r.Texture].ResolveSrv);
                    }
                    Ctx.Draw((uint)r.Count, (uint)(baseVertex + r.Start));
                }
            }
            Ctx.ResolveSubresource(t.Resolve, 0, t.Msaa, 0, Format.B8G8R8A8_UNorm);
        }
        // the glass pictures first, at half size
        for (int i = 0; i < canvas.GlassCount; i++)
        {
            var gl = canvas.Glass[i];
            if (i >= glass.Count || glass[i].W != gl.Width || glass[i].H != gl.Height)
            {
                var t = new Targets(Device, gl.Width, gl.Height, Samples);
                if (i < glass.Count) { glass[i].Dispose(); glass[i] = t; } else glass.Add(t);
            }
            Pass(gl, glass[i], baseOf[i], null);
        }
        var m = canvas.Main;
        if (main == null || main.W != m.Width || main.H != m.Height) { main?.Dispose(); main = new Targets(Device, m.Width, m.Height, Samples); }
        Pass(m, main, baseOf[canvas.GlassCount], glass);
        Ctx.PSSetShaderResource(4, null!);
    }

    /// Averages the resolved drawing down into `dst` (dstW × dstH pixels) at `opacity`.
    public void DrawDown(ID3D11ShaderResourceView src, ID3D11RenderTargetView dst, int dstW, int dstH, double opacity)
    {
        Ctx.OMSetRenderTargets(dst, null!);
        Ctx.RSSetViewport(0, 0, dstW, dstH, 0, 1);
        SetConstants(presentCB, dstW, dstH, (float)opacity, 0);
        Ctx.IASetInputLayout(null!);
        Ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        Ctx.VSSetShader(vsFull);
        Ctx.PSSetShader(psDown);
        Ctx.PSSetConstantBuffer(0, presentCB);
        Ctx.PSSetShaderResource(0, src);
        Ctx.PSSetSampler(0, linearClamp);
        Ctx.OMSetBlendState(replace);
        Ctx.OMSetDepthStencilState(noStencil, 0);
        Ctx.RSSetState(raster);
        Ctx.Draw(3, 0);
        Ctx.PSSetShaderResource(0, null!);
    }

    bool disposed;
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        vertices.Dispose(); paints.Dispose(); clips.Dispose(); stops.Dispose(); offs.Dispose();
        viewCB.Dispose(); presentCB.Dispose(); sampler.Dispose(); linearClamp.Dispose(); raster.Dispose();
        once.Dispose(); noStencil.Dispose(); replace.Dispose(); over.Dispose(); additive.Dispose();
        layout.Dispose(); psDown.Dispose(); vsFull.Dispose(); ps.Dispose(); vs.Dispose();
        Factory.Dispose(); DxgiDevice.Dispose();
        Ctx.ClearState(); Ctx.Flush(); Ctx.Dispose(); Device.Dispose();
    }
}
