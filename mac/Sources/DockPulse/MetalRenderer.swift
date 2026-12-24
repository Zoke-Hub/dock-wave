// Dock Wave · draws the looks with Metal, straight on the graphics chip (no web page, no helper processes).
// Canvas.swift records each frame's shapes; this file turns them into GPU passes: one half-size pass per
// glass picture, then the main pass into the window, 4× multisampled for smooth edges.
// Needs: Canvas (the recorded shapes), Looks (draws each frame).
// Gives: MetalEngine, LooksView (the view each overlay window shows).
import AppKit
import Metal
import QuartzCore

private let shaderSource = """
#include <metal_stdlib>
using namespace metal;
struct Vtx { packed_float2 pos; uint paint; uint clipA; uint clipB; float alpha; };
struct Paint { float4 inv0; float4 inv1; float4 geom; float4 color; float4 extra; };
struct Clip { float4 inv0; float4 inv1; float4 rect; float4 radius; };
struct VOut { float4 position [[position]]; float2 dev; uint paint [[flat]]; uint clipA [[flat]]; uint clipB [[flat]]; float alpha; };

vertex VOut vmain(uint vid [[vertex_id]], const device Vtx* v [[buffer(0)]], constant float2& vp [[buffer(1)]]) {
    Vtx x = v[vid]; VOut o; float2 p = float2(x.pos);
    o.position = float4(p.x / vp.x * 2.0 - 1.0, 1.0 - p.y / vp.y * 2.0, 0.0, 1.0);
    o.dev = p; o.paint = x.paint; o.clipA = x.clipA; o.clipB = x.clipB; o.alpha = x.alpha;
    return o;
}
static float2 toUser(float4 i0, float4 i1, float2 d) { return float2(i0.x * d.x + i0.z * d.y + i1.x, i0.y * d.x + i0.w * d.y + i1.y); }
static float clipCov(const device Clip& c, float2 d) {
    float2 u = toUser(c.inv0, c.inv1, d);
    float2 h = c.rect.zw * 0.5; float2 ctr = c.rect.xy + h; float r = c.radius.x;
    float2 q = abs(u - ctr) - (h - r);
    float sd = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
    float aa = max(1e-4, 0.7071 * length(float2(length(c.inv0.xy), length(c.inv0.zw))));   // user units per pixel
    return clamp(0.5 - sd / aa, 0.0, 1.0);
}
static float4 lookup(float t, uint s0, uint n, const device float4* stops, const device float* offs) {
    if (n == 0) return float4(0.0);
    if (t <= offs[s0]) return stops[s0];
    for (uint i = 1; i < n; i++) {
        float o1 = offs[s0 + i];
        if (t <= o1) { float o0 = offs[s0 + i - 1]; float f = o1 > o0 ? (t - o0) / (o1 - o0) : 1.0; return mix(stops[s0 + i - 1], stops[s0 + i], f); }
    }
    return stops[s0 + n - 1];
}
fragment float4 fmain(VOut in [[stage_in]], const device Paint* paints [[buffer(0)]], const device Clip* clips [[buffer(1)]],
                      const device float4* stops [[buffer(2)]], const device float* offs [[buffer(3)]],
                      texture2d<float> tex [[texture(0)]], sampler smp [[sampler(0)]]) {
    Paint p = paints[in.paint];
    float4 col;
    uint type = uint(p.inv1.z + 0.5), n = uint(p.inv1.w + 0.5), s0 = uint(p.extra.x + 0.5);
    if (type == 0) { col = p.color; }
    else if (type == 3) { col = tex.sample(smp, in.dev * p.geom.xy); }
    else {
        float2 u = toUser(p.inv0, p.inv1, in.dev);
        float t;
        if (type == 1) {
            float2 a = p.geom.xy, d = p.geom.zw - p.geom.xy; float dd = dot(d, d);
            if (dd < 1e-12) return float4(0.0);
            t = dot(u - a, d) / dd;
        } else {
            if (p.geom.w <= 0.0) return float4(0.0);
            t = length(u - p.geom.xy) / p.geom.w;
        }
        col = lookup(clamp(t, 0.0, 1.0), s0, n, stops, offs);
    }
    float cov = in.alpha;
    if (in.clipA != 0) cov *= clipCov(clips[in.clipA], in.dev);
    if (in.clipB != 0) cov *= clipCov(clips[in.clipB], in.dev);
    return col * cov;
}
vertex float4 vfull(uint vid [[vertex_id]]) {
    float2 p = float2((vid << 1) & 2, vid & 2);
    return float4(p * 2.0 - 1.0, 0.0, 1.0);
}
fragment float4 fnone() { return float4(0.0); }
"""

/// The GPU, its compiled shaders and the fixed drawing states, shared by every view.
final class MetalEngine {
    static let shared = MetalEngine()
    let device: MTLDevice
    let queue: MTLCommandQueue
    let samples = 4
    private(set) var additive: MTLRenderPipelineState!
    private(set) var over: MTLRenderPipelineState!
    private(set) var stencilWipe: MTLRenderPipelineState!
    private(set) var noStencil: MTLDepthStencilState!
    private(set) var once: MTLDepthStencilState!
    private(set) var wipe: MTLDepthStencilState!
    private(set) var sampler: MTLSamplerState!
    private(set) var failure: String?

    private init() {
        device = MTLCreateSystemDefaultDevice()!
        queue = device.makeCommandQueue()!
        do {
            let lib = try device.makeLibrary(source: shaderSource, options: nil)
            func pipe(_ add: Bool?) throws -> MTLRenderPipelineState {
                let d = MTLRenderPipelineDescriptor()
                d.rasterSampleCount = samples
                d.stencilAttachmentPixelFormat = .stencil8
                let ca = d.colorAttachments[0]!
                ca.pixelFormat = .bgra8Unorm
                if let add {
                    d.vertexFunction = lib.makeFunction(name: "vmain"); d.fragmentFunction = lib.makeFunction(name: "fmain")
                    ca.isBlendingEnabled = true
                    ca.rgbBlendOperation = .add; ca.alphaBlendOperation = .add
                    ca.sourceRGBBlendFactor = .one; ca.sourceAlphaBlendFactor = .one
                    ca.destinationRGBBlendFactor = add ? .one : .oneMinusSourceAlpha
                    ca.destinationAlphaBlendFactor = add ? .one : .oneMinusSourceAlpha
                } else {
                    d.vertexFunction = lib.makeFunction(name: "vfull"); d.fragmentFunction = lib.makeFunction(name: "fnone")
                    ca.writeMask = []
                }
                return try device.makeRenderPipelineState(descriptor: d)
            }
            additive = try pipe(true); over = try pipe(false); stencilWipe = try pipe(nil)
        } catch { failure = "\(error)" }
        func ds(_ cmp: MTLCompareFunction, _ pass: MTLStencilOperation) -> MTLDepthStencilState {
            let d = MTLDepthStencilDescriptor()
            let s = MTLStencilDescriptor(); s.stencilCompareFunction = cmp; s.depthStencilPassOperation = pass
            s.stencilFailureOperation = .keep; s.depthFailureOperation = .keep
            d.frontFaceStencil = s; d.backFaceStencil = s
            return device.makeDepthStencilState(descriptor: d)!
        }
        noStencil = ds(.always, .keep)
        once = ds(.notEqual, .replace)       // a shape paints each pixel once, then marks it
        wipe = ds(.always, .replace)          // with reference 0: clears the marks
        let sd = MTLSamplerDescriptor(); sd.minFilter = .linear; sd.magFilter = .linear
        sd.sAddressMode = .clampToZero; sd.tAddressMode = .clampToZero
        sampler = device.makeSamplerState(descriptor: sd)
    }

    /// Reusable render targets of one size (a multisampled colour + stencil, resolved into `resolve`).
    final class Targets {
        let msaa: MTLTexture, stencil: MTLTexture, resolve: MTLTexture?
        init(_ dev: MTLDevice, _ w: Int, _ h: Int, samples: Int, withResolve: Bool) {
            func tex(_ fmt: MTLPixelFormat, _ ms: Bool, _ usage: MTLTextureUsage) -> MTLTexture {
                let d = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: fmt, width: max(1, w), height: max(1, h), mipmapped: false)
                if ms { d.textureType = .type2DMultisample; d.sampleCount = samples }
                d.usage = usage; d.storageMode = .private
                return dev.makeTexture(descriptor: d)!
            }
            msaa = tex(.bgra8Unorm, true, .renderTarget)
            stencil = tex(.stencil8, true, .renderTarget)
            resolve = withResolve ? tex(.bgra8Unorm, false, [.renderTarget, .shaderRead]) : nil
        }
        var w: Int { msaa.width }; var h: Int { msaa.height }
    }

    /// Encodes every pass of a recorded frame. The main pass resolves into `into`.
    func encode(_ canvas: Canvas, into: MTLTexture, cmd: MTLCommandBuffer, main mainT: inout Targets?, glass glassT: inout [Targets]) {
        guard failure == nil else { return }
        func buf<T>(_ a: [T]) -> MTLBuffer? {
            a.isEmpty ? device.makeBuffer(length: 64) : a.withUnsafeBytes { device.makeBuffer(bytes: $0.baseAddress!, length: max(64, $0.count)) }
        }
        let paints = buf(canvas.paints), clips = buf(canvas.clips), stops = buf(canvas.stops.isEmpty ? [SIMD4<Float>.zero] : canvas.stops),
            offs = buf(canvas.stopOffsets.isEmpty ? [Float(0)] : canvas.stopOffsets)
        func pass(_ list: CanvasList, _ t: Targets, resolveTo: MTLTexture, textures: [MTLTexture]) {
            let rp = MTLRenderPassDescriptor()
            rp.colorAttachments[0].texture = t.msaa
            rp.colorAttachments[0].resolveTexture = resolveTo
            rp.colorAttachments[0].loadAction = .clear
            rp.colorAttachments[0].clearColor = MTLClearColor(red: 0, green: 0, blue: 0, alpha: 0)
            rp.colorAttachments[0].storeAction = .multisampleResolve
            rp.stencilAttachment.texture = t.stencil
            rp.stencilAttachment.loadAction = .clear; rp.stencilAttachment.clearStencil = 0
            rp.stencilAttachment.storeAction = .dontCare
            guard let enc = cmd.makeRenderCommandEncoder(descriptor: rp) else { return }
            defer { enc.endEncoding() }
            guard !list.vertices.isEmpty, let vb = buf(list.vertices) else { return }
            var vp = SIMD2<Float>(Float(list.width), Float(list.height))
            enc.setVertexBuffer(vb, offset: 0, index: 0)
            enc.setVertexBytes(&vp, length: 8, index: 1)
            enc.setFragmentBuffer(paints, offset: 0, index: 0); enc.setFragmentBuffer(clips, offset: 0, index: 1)
            enc.setFragmentBuffer(stops, offset: 0, index: 2); enc.setFragmentBuffer(offs, offset: 0, index: 3)
            enc.setFragmentSamplerState(sampler, index: 0)
            var bound: Int? = -1
            for r in list.runs {
                if r.kind == .stencilClear {
                    enc.setRenderPipelineState(stencilWipe); enc.setDepthStencilState(wipe); enc.setStencilReferenceValue(0)
                    enc.drawPrimitives(type: .triangle, vertexStart: 0, vertexCount: 3)
                    continue
                }
                guard r.count > 0 else { continue }
                enc.setRenderPipelineState(r.additive ? additive : over)
                if r.stencilRef != 0 { enc.setDepthStencilState(once); enc.setStencilReferenceValue(r.stencilRef) }
                else { enc.setDepthStencilState(noStencil) }
                if r.texture != bound {
                    bound = r.texture
                    if let i = r.texture, i < textures.count { enc.setFragmentTexture(textures[i], index: 0) }
                }
                enc.drawPrimitives(type: .triangle, vertexStart: r.start, vertexCount: r.count)
            }
        }
        // the glass pictures first, at half size
        var pictures: [MTLTexture] = []
        for i in 0..<canvas.glassCount {
            let gl = canvas.glass[i]
            if i >= glassT.count || glassT[i].w != gl.width || glassT[i].h != gl.height {
                let t = Targets(device, gl.width, gl.height, samples: samples, withResolve: true)
                if i < glassT.count { glassT[i] = t } else { glassT.append(t) }
            }
            pass(gl, glassT[i], resolveTo: glassT[i].resolve!, textures: [])
            pictures.append(glassT[i].resolve!)
        }
        let m = canvas.main
        if mainT == nil || mainT!.w != into.width || mainT!.h != into.height {
            mainT = Targets(device, into.width, into.height, samples: samples, withResolve: false)
        }
        pass(m, mainT!, resolveTo: into, textures: pictures)
    }
}

/// A see-through view that shows one place's looks (the Dock, or the screen's bottom edge) drawn with Metal.
final class LooksView: NSView {
    let looks = Looks()
    private let canvas = Canvas()
    private let metal = CAMetalLayer()
    private var mainT: MetalEngine.Targets?
    private var glassT: [MetalEngine.Targets] = []
    private(set) var framesDrawn = 0
    /// the clock the looks' own timings use (switches, crossfades); a test can replace it
    var clock: () -> Double = { CACurrentMediaTime() }

    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        metal.device = MetalEngine.shared.device
        metal.pixelFormat = .bgra8Unorm
        metal.isOpaque = false
        metal.framebufferOnly = true
        metal.colorspace = CGColorSpace(name: CGColorSpace.sRGB)
        metal.backgroundColor = .clear
        metal.maximumDrawableCount = 3
        metal.minificationFilter = .linear     // a 2x drawing is averaged down to the screen's pixels
        layer = metal
    }
    required init?(coder: NSCoder) { fatalError() }
    override var isFlipped: Bool { true }
    override func makeBackingLayer() -> CALayer { metal }

    private var scaleFactor: CGFloat { window?.backingScaleFactor ?? NSScreen.main?.backingScaleFactor ?? 1 }

    /// Draws one frame of state `s` (nil: shows nothing).
    func render(_ s: FrameState?) {
        // on a 1x screen the looks are drawn at twice the size and averaged down: with 4x multisampling that is 16
        // samples a pixel, as smooth as the canvas drawing the looks were made with (4 alone left thin waves steppy)
        let sc = scaleFactor * (scaleFactor < 2 ? 2 : 1), size = bounds.size
        guard size.width >= 1, size.height >= 1 else { return }
        let W = Int((size.width * sc).rounded()), H = Int((size.height * sc).rounded())
        metal.contentsScale = sc
        if metal.drawableSize != CGSize(width: W, height: H) { metal.drawableSize = CGSize(width: W, height: H) }
        canvas.beginFrame(width: W, height: H)
        if let s {
            CATransaction.begin(); CATransaction.setDisableActions(true)
            metal.opacity = Float(s.alpha)
            CATransaction.commit()
            looks.frame(s, canvas: canvas, dpr: Double(sc), viewW: Double(size.width), viewH: Double(size.height), now: clock())
        }
        guard let drawable = metal.nextDrawable(), let cmd = MetalEngine.shared.queue.makeCommandBuffer() else { return }
        MetalEngine.shared.encode(canvas, into: drawable.texture, cmd: cmd, main: &mainT, glass: &glassT)
        cmd.present(drawable)
        cmd.commit()
        framesDrawn += 1
    }

    /// Shows nothing until the next frame (used when a look is put away).
    func clear() { looks.reset(); render(nil) }
}
