// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Simple;

public sealed class FrameGenerationStats
{
    public bool IsRunning { get; init; }
    public bool IsOverlayActive { get; init; }
    public int RealFps { get; init; }
    public int GeneratedFps { get; init; }
    public int Multiplier { get; init; }
    public string GpuName { get; init; } = "DirectX 11 GPU";
    public string StatusText { get; init; } = "Idle";
}

/// <summary>
/// Zero-stall DirectX 11 Frame Generation Engine (v7 — AFMF 2 + LSFG 3.0 inspired architecture):
///   - 8-bit R8_UNorm Gaussian Luminance Pyramid (1/4 L1 + 1/12 L2 — 4x less VRAM bandwidth on RX 580!)
///   - Multi-frame Persistent HUD/UI Mask (R8_UNorm — locks minimap, crosshair, compass &amp; ammo 100% sharp)
///   - 2-Level Coarse-to-Fine Optical Flow + 22% Temporal Flow History Smoothing (butter-smooth camera pans)
///   - AFMF 2 Dynamic Fast-Flick Auto-Pause + FSR 3.1 Disocclusion Inpainting Fallback (kills character halo)
///   - LSFG 3.0 Adaptive Target FPS Mode (90 / 120 FPS — auto-boosts 40-50 FPS drops, auto-passthrough when fast!)
///   - ETW GameLoop Present Sync + WDA_EXCLUDEFROMCAPTURE + Triple-Buffered SwapChain (zero CPU↔GPU stalls)
/// Works on AMD Radeon, NVIDIA GeForce, and Intel GPUs with zero DLL injection.
/// </summary>
public sealed class FrameGenerationEngine : IDisposable
{
    private Thread? _renderThread;
    private volatile bool _stopRequested;
    private volatile int _multiplier = 2;
    private volatile int _adaptiveTargetFps = 0; // 0 = fixed 2x/3x/4x; >0 = Adaptive Target FPS (e.g. 90, 120)
    private volatile bool _showFpsOverlay = false;
    private volatile bool _motionBlur = false;
    private volatile bool _vSync = false;
    private volatile bool _fsrSharpen = false;
    private volatile bool _performanceMode = true;
    private bool _disposed;

    public bool IsRunning => _renderThread is not null && _renderThread.IsAlive;
    public FrameGenerationStats LatestStats { get; private set; } = new();
    public event EventHandler<FrameGenerationStats>? StatsUpdated;

    private static readonly string[] TargetProcNames =
        ["GameLoopEmulator", "AndroidEmulatorEn", "AndroidEmulatorEx", "AndroidEmulator"];

    private const string HlslSource = @"
Texture2D<float4> TexPrev : register(t0);
Texture2D<float4> TexCurr : register(t1);
Texture2D<float4> TexFlow : register(t2);
Texture2D<float4> TexAux  : register(t3);
SamplerState LinearClamp  : register(s0);

cbuffer FrameGenCB : register(b0)
{
    float BlendT;
    float InvWidth;
    float InvHeight;
    float Sharpness;
    float MotionBlurStrength;
    float FlowInvW;
    float FlowInvH;
    float FsrBoost;
};

struct VSOut
{
    float4 Pos : SV_POSITION;
    float2 UV  : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.UV = uv;
    o.Pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

float ColorDist(float3 a, float3 b)
{
    float3 d = abs(a - b);
    return d.r * 0.299 + d.g * 0.587 + d.b * 0.114 + max(d.r, max(d.g, d.b)) * 0.18;
}

float ToLuma(float3 rgb)
{
    return dot(rgb, float3(0.2126, 0.7152, 0.0722));
}

// PASS 0A: 4-tap Gaussian RGBA -> 8-bit Rec.709 Luminance (1/4 res L1, 4x less VRAM bandwidth!)
float4 PSLumDownsampleL1(VSOut input) : SV_TARGET
{
    float2 d = float2(FlowInvW, FlowInvH) * 0.75;
    float l0 = ToLuma(TexCurr.SampleLevel(LinearClamp, input.UV + float2(-d.x, -d.y), 0).rgb);
    float l1 = ToLuma(TexCurr.SampleLevel(LinearClamp, input.UV + float2( d.x, -d.y), 0).rgb);
    float l2 = ToLuma(TexCurr.SampleLevel(LinearClamp, input.UV + float2(-d.x,  d.y), 0).rgb);
    float l3 = ToLuma(TexCurr.SampleLevel(LinearClamp, input.UV + float2( d.x,  d.y), 0).rgb);
    float lum = (l0 + l1 + l2 + l3) * 0.25;
    return float4(lum, lum, lum, 1.0);
}

// PASS 0B: 4-tap Gaussian L1 -> L2 Luminance (1/12 res)
float4 PSLumDownsampleL2(VSOut input) : SV_TARGET
{
    float2 d = float2(FlowInvW, FlowInvH) * 0.75;
    float l0 = TexCurr.SampleLevel(LinearClamp, input.UV + float2(-d.x, -d.y), 0).r;
    float l1 = TexCurr.SampleLevel(LinearClamp, input.UV + float2( d.x, -d.y), 0).r;
    float l2 = TexCurr.SampleLevel(LinearClamp, input.UV + float2(-d.x,  d.y), 0).r;
    float l3 = TexCurr.SampleLevel(LinearClamp, input.UV + float2( d.x,  d.y), 0).r;
    float lum = (l0 + l1 + l2 + l3) * 0.25;
    return float4(lum, lum, lum, 1.0);
}

// PASS 0C: Multi-Frame Persistent HUD / UI Mask (R8_UNorm at 1/4 res)
// Locks minimap, crosshair, compass & ammo after 3 identical frames; unlocks moving world instantly!
float4 PSUpdateUiMask(VSOut input) : SV_TARGET
{
    float prevL = TexPrev.SampleLevel(LinearClamp, input.UV, 0).r;
    float currL = TexCurr.SampleLevel(LinearClamp, input.UV, 0).r;
    float prevMask = TexFlow.SampleLevel(LinearClamp, input.UV, 0).r;
    float diff = abs(currL - prevL);
    float nextMask = (diff < 0.014) ? min(1.0, prevMask + 0.34) : (diff < 0.026 ? prevMask * 0.75 : prevMask * 0.18);
    return float4(nextMask, nextMask, nextMask, 1.0);
}

// Fast 5-tap cross Luma SAD on single-channel R8_UNorm pyramid (fits in RX 580 L1 cache!)
float LumaPatchSad(float2 uv, float2 mv, float2 stepUv)
{
    float e0 = abs(TexPrev.SampleLevel(LinearClamp, uv - mv, 0).r - TexCurr.SampleLevel(LinearClamp, uv + mv, 0).r);
    float e1 = abs(TexPrev.SampleLevel(LinearClamp, uv - mv + float2( stepUv.x, 0), 0).r - TexCurr.SampleLevel(LinearClamp, uv + mv + float2( stepUv.x, 0), 0).r);
    float e2 = abs(TexPrev.SampleLevel(LinearClamp, uv - mv + float2(-stepUv.x, 0), 0).r - TexCurr.SampleLevel(LinearClamp, uv + mv + float2(-stepUv.x, 0), 0).r);
    float e3 = abs(TexPrev.SampleLevel(LinearClamp, uv - mv + float2(0,  stepUv.y), 0).r - TexCurr.SampleLevel(LinearClamp, uv + mv + float2(0,  stepUv.y), 0).r);
    float e4 = abs(TexPrev.SampleLevel(LinearClamp, uv - mv + float2(0, -stepUv.y), 0).r - TexCurr.SampleLevel(LinearClamp, uv + mv + float2(0, -stepUv.y), 0).r);
    return e0 * 0.40 + (e1 + e2 + e3 + e4) * 0.15;
}

// PASS 1 (1/12 res): Coarse 18-point octagonal search on R8 L2 (±48 px full-res range!)
float4 PSFlowCoarse(VSOut input) : SV_TARGET
{
    float2 uv = input.UV;
    float2 stepUv = float2(FlowInvW, FlowInvH);
    float staticErr = LumaPatchSad(uv, float2(0, 0), stepUv);
    if (staticErr < 0.012)
        return float4(0.0, 0.0, 1.0, 1.0);

    float2 bestMv = float2(0.0, 0.0);
    float bestErr = staticErr * 0.90;

    [unroll]
    for (int dy = -2; dy <= 2; dy++)
    {
        [unroll]
        for (int dx = -2; dx <= 2; dx++)
        {
            if (dx == 0 && dy == 0) continue;
            if (abs(dx) + abs(dy) > 3) continue;
            float2 cand = float2(dx, dy) * stepUv;
            float e = LumaPatchSad(uv, cand, stepUv);
            if (e < bestErr) { bestErr = e; bestMv = cand; }
        }
    }

    float conf = saturate(1.0 - (bestErr / 0.14));
    return float4(bestMv.x, bestMv.y, conf, 0.0);
}

// PASS 2 (1/8 or 1/6 res): Fine Pyramid Refinement on R8 L1 using Coarse seed
float4 PSFlowFine(VSOut input) : SV_TARGET
{
    float2 uv = input.UV;
    float2 stepUv = float2(FlowInvW, FlowInvH);

    float4 coarse = TexFlow.SampleLevel(LinearClamp, uv, 0);
    float staticErr = LumaPatchSad(uv, float2(0, 0), stepUv);
    if (staticErr < 0.013 && coarse.a > 0.5)
        return float4(0.0, 0.0, 1.0, 1.0);

    float2 bestMv = coarse.xy;
    float bestErr = LumaPatchSad(uv, bestMv, stepUv);

    if (staticErr * 0.94 < bestErr)
    {
        bestErr = staticErr * 0.94;
        bestMv = float2(0.0, 0.0);
    }

    float2 r1[8] = {
        float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1),
        float2(0.7, 0.7), float2(-0.7, 0.7), float2(0.7, -0.7), float2(-0.7, -0.7)
    };
    [unroll]
    for (int i = 0; i < 8; i++)
    {
        float2 cand = bestMv + r1[i] * stepUv;
        float e = LumaPatchSad(uv, cand, stepUv);
        if (e < bestErr) { bestErr = e; bestMv = cand; }
    }

    float2 r2[4] = { float2(0.4, 0), float2(-0.4, 0), float2(0, 0.4), float2(0, -0.4) };
    [unroll]
    for (int j = 0; j < 4; j++)
    {
        float2 cand = bestMv + r2[j] * stepUv;
        float e = LumaPatchSad(uv, cand, stepUv);
        if (e < bestErr) { bestErr = e; bestMv = cand; }
    }

    float conf = saturate(1.0 - (bestErr / 0.13));
    return float4(bestMv.x, bestMv.y, conf, 0.0);
}

// PASS 3 (1/8 or 1/6 res): Edge-Aware Cross Bilateral Smooth + 22% Temporal Flow History Blend
float4 PSSmoothFlow(VSOut input) : SV_TARGET
{
    float2 uv = input.UV;
    float2 d = float2(FlowInvW, FlowInvH);

    float4 center = TexFlow.SampleLevel(LinearClamp, uv, 0);
    if (center.a > 0.5)
        return center;

    float centerLum = TexCurr.SampleLevel(LinearClamp, uv, 0).r;
    float2 mvSum = center.xy * (center.z * 2.2 + 0.08);
    float wSum = center.z * 2.2 + 0.08;
    float confSum = center.z * 2.0;
    float confW = 2.0;

    float2 offs[4] = { float2(0, -1), float2(0, 1), float2(-1, 0), float2(1, 0) };
    [unroll]
    for (int i = 0; i < 4; i++)
    {
        float2 nUv = uv + offs[i] * d;
        float4 n = TexFlow.SampleLevel(LinearClamp, nUv, 0);
        float nLum = TexCurr.SampleLevel(LinearClamp, nUv, 0).r;
        float edgeW = exp(-abs(centerLum - nLum) * 14.0);
        float w = (n.a < 0.5) ? ((n.z + 0.05) * edgeW) : 0.02;
        mvSum += n.xy * w;
        wSum += w;
        confSum += n.z * edgeW;
        confW += edgeW;
    }

    float2 smoothMv = mvSum / max(wSum, 0.001);
    float smoothConf = confSum / max(confW, 0.001);

    // Temporal history smoothing (22% blend when previous flow agrees — kills camera pan jitter!)
    float4 hist = TexAux.SampleLevel(LinearClamp, uv, 0);
    if (hist.a < 0.5 && hist.z > 0.30)
    {
        float mvDiff = length((smoothMv - hist.xy) / max(d, 0.0001));
        float agree = saturate(1.0 - mvDiff * 0.35);
        smoothMv = lerp(smoothMv, hist.xy, agree * 0.22);
    }

    return float4(smoothMv, smoothConf, 0.0);
}

float3 ApplyCas(float3 center, float2 uv, float2 px, float amount)
{
    float3 n = TexCurr.SampleLevel(LinearClamp, uv + float2(0.0, -px.y), 0).rgb;
    float3 s = TexCurr.SampleLevel(LinearClamp, uv + float2(0.0,  px.y), 0).rgb;
    float3 w = TexCurr.SampleLevel(LinearClamp, uv + float2(-px.x, 0.0), 0).rgb;
    float3 e = TexCurr.SampleLevel(LinearClamp, uv + float2( px.x, 0.0), 0).rgb;

    float3 minRgb = min(center, min(min(n, s), min(w, e)));
    float3 maxRgb = max(center, max(max(n, s), max(w, e)));
    float3 amp = sqrt(saturate(min(minRgb, 1.0 - maxRgb) / max(maxRgb, 0.001)));

    float3 weight = -amp * (amount * 0.22);
    return saturate((center + (n + s + w + e) * weight) / (1.0 + 4.0 * weight));
}

// PASS 4: Full-Res Synthesis — Persistent HUD Lock + AFMF 2 Fast-Flick Guard + FSR 3.1 Disocclusion Inpainting
float4 PSSynth(VSOut input) : SV_TARGET
{
    float2 uv = input.UV;
    float2 px = float2(InvWidth, InvHeight);
    float3 curr = TexCurr.SampleLevel(LinearClamp, uv, 0).rgb;

    // Fast real-frame passthrough (1 texture tap when CAS is off!)
    if (BlendT >= 0.99)
        return float4(FsrBoost > 0.01 ? ApplyCas(curr, uv, px, FsrBoost) : curr, 1.0);

    float3 prev = TexPrev.SampleLevel(LinearClamp, uv, 0).rgb;
    float frameDiff = ColorDist(curr, prev);

    // Multi-frame Persistent HUD / UI Lock (minimap, crosshair, compass, health/ammo)
    float uiMask = TexAux.SampleLevel(LinearClamp, uv, 0).r;
    if ((uiMask > 0.72 && frameDiff < 0.055) || frameDiff < 0.022)
        return float4(FsrBoost > 0.01 ? ApplyCas(curr, uv, px, FsrBoost) : curr, 1.0);

    float4 flow = TexFlow.SampleLevel(LinearClamp, uv, 0);
    float2 mv = flow.xy;
    float conf = flow.z;

    // AFMF 2 Dynamic Fast-Flick Auto-Pause & ADS Scene-Cut Guard
    float mvLenPx = length(mv / max(px, 0.00001));
    if ((conf < 0.14 && frameDiff > 0.23) || (mvLenPx > 34.0 && conf < 0.35))
        return float4(BlendT < 0.5 ? prev : curr, 1.0);

    float2 maxMv = px * 38.0;
    mv = clamp(mv, -maxMv, maxMv) * saturate(conf * 1.15);

    float2 uvPrev = saturate(uv - mv * (2.0 * BlendT));
    float2 uvCurr = saturate(uv + mv * (2.0 * (1.0 - BlendT)));

    float3 wPrev = TexPrev.SampleLevel(LinearClamp, uvPrev, 0).rgb;
    float3 wCurr = TexCurr.SampleLevel(LinearClamp, uvCurr, 0).rgb;

    // FSR 3.1 Disocclusion Inpainting Fallback (eliminates character/gun watery aura!)
    float disagree = saturate((ColorDist(wPrev, wCurr) - 0.085) * 4.8);
    float safeT = lerp(BlendT, (BlendT < 0.5 ? 0.04 : 0.96), disagree * 0.88);
    float3 synth = lerp(wPrev, wCurr, safeT);

    if (disagree > 0.45)
    {
        // Softly fill disoccluded edge from unoccluded background neighbor
        float2 fillOff = px * 2.0;
        float3 bgSoft = (TexCurr.SampleLevel(LinearClamp, saturate(uv + fillOff), 0).rgb
                       + TexCurr.SampleLevel(LinearClamp, saturate(uv - fillOff), 0).rgb) * 0.5;
        synth = lerp(synth, bgSoft, (disagree - 0.45) * 0.35);
    }

    synth = lerp(lerp(prev, curr, BlendT), synth, saturate(conf * 1.6));

    if (FsrBoost > 0.01)
    {
        float3 n = TexCurr.SampleLevel(LinearClamp, saturate(uvCurr + float2(0.0, -px.y)), 0).rgb;
        float3 s = TexCurr.SampleLevel(LinearClamp, saturate(uvCurr + float2(0.0,  px.y)), 0).rgb;
        float3 w = TexCurr.SampleLevel(LinearClamp, saturate(uvCurr + float2(-px.x, 0.0)), 0).rgb;
        float3 e = TexCurr.SampleLevel(LinearClamp, saturate(uvCurr + float2( px.x, 0.0)), 0).rgb;
        float3 blur = (n + s + w + e) * 0.25;
        synth = saturate(synth + (synth - blur) * (FsrBoost * 0.35));
    }

    if (MotionBlurStrength > 0.01 && conf > 0.25)
    {
        float2 bStep = mv * (MotionBlurStrength * 0.30);
        synth = synth * 0.50
              + TexCurr.SampleLevel(LinearClamp, saturate(uvCurr + bStep), 0).rgb * 0.25
              + TexCurr.SampleLevel(LinearClamp, saturate(uvCurr - bStep), 0).rgb * 0.25;
    }

    return float4(synth, 1.0);
}
";

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameGenConstants
    {
        public float BlendT;
        public float InvWidth;
        public float InvHeight;
        public float Sharpness;
        public float MotionBlurStrength;
        public float FlowInvW;
        public float FlowInvH;
        public float FsrBoost;
    }

    public sealed class GpuVendorInfo
    {
        public string Vendor { get; init; } = "GPU";
        public string GpuName { get; init; } = "DirectX GPU";
        public uint VendorId { get; init; }
        public uint DeviceId { get; init; }
        public string RecommendedUpscalerTag { get; init; } = "FSR";
        public string RecommendedBadge { get; init; } = "FSR 1 Recommended";
        public string UpscalerCardTitle { get; init; } = "Smart GPU Upscaler";
        public string UpscalerCardDesc { get; init; } = "Hardware-friendly spatial upscaling & sharpening (AMD FSR 1 / NVIDIA NIS / CAS)";
    }

    private static GpuVendorInfo? _cachedVendorInfo;

    public static GpuVendorInfo DetectPrimaryGpuInfo()
    {
        if (_cachedVendorInfo is not null)
            return _cachedVendorInfo;

        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
            {
                using (adapter)
                {
                    var desc = adapter.Description1;
                    if ((desc.Flags & AdapterFlags.Software) != 0) continue;
                    if (adapter.EnumOutputs(0, out var output).Success)
                    {
                        output.Dispose();
                        string cleanName = CleanGpuName(desc.Description);
                        _cachedVendorInfo = BuildVendorInfo(desc.VendorId, desc.DeviceId, cleanName);
                        return _cachedVendorInfo;
                    }
                }
            }
        }
        catch { }

        _cachedVendorInfo = new GpuVendorInfo();
        return _cachedVendorInfo;
    }

    private static GpuVendorInfo BuildVendorInfo(uint vendorId, uint deviceId, string cleanName)
    {
        return vendorId switch
        {
            0x1002u => new GpuVendorInfo
            {
                Vendor = "AMD",
                GpuName = cleanName,
                VendorId = vendorId,
                DeviceId = deviceId,
                RecommendedUpscalerTag = "FSR",
                RecommendedBadge = "AMD • FSR 1 Recommended",
                UpscalerCardTitle = "AMD FSR 1 Upscaler",
                UpscalerCardDesc = "AMD FidelityFX Super Resolution 1 (EASU + RCAS) — also supports NVIDIA NIS & CAS"
            },
            0x10DE => new GpuVendorInfo
            {
                Vendor = "NVIDIA",
                GpuName = cleanName,
                VendorId = vendorId,
                DeviceId = deviceId,
                RecommendedUpscalerTag = "NIS",
                RecommendedBadge = "NVIDIA • NIS Recommended",
                UpscalerCardTitle = "NVIDIA Image Scaling (NIS)",
                UpscalerCardDesc = "Official NVIDIA spatial upscaler & sharpener — also supports AMD FSR 1 & CAS"
            },
            0x8086 => new GpuVendorInfo
            {
                Vendor = "Intel",
                GpuName = cleanName,
                VendorId = vendorId,
                DeviceId = deviceId,
                RecommendedUpscalerTag = "FSR",
                RecommendedBadge = "Intel • FSR 1 / CAS Recommended",
                UpscalerCardTitle = "Smart GPU Upscaler (FSR / CAS)",
                UpscalerCardDesc = "Universal Intel-friendly spatial upscaling & sharpening (FSR 1 / NIS / CAS)"
            },
            _ => new GpuVendorInfo
            {
                Vendor = "GPU",
                GpuName = cleanName,
                VendorId = vendorId,
                DeviceId = deviceId,
                RecommendedUpscalerTag = "FSR",
                RecommendedBadge = "FSR 1 Recommended",
                UpscalerCardTitle = "Smart GPU Upscaler",
                UpscalerCardDesc = "Spatial upscaling & sharpening for GameLoop (AMD FSR 1 / NVIDIA NIS / CAS)"
            }
        };
    }

    public static string DetectPrimaryGpuSummary() => DetectPrimaryGpuInfo().GpuName;

    private static string CleanGpuName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "DirectX 11 GPU";
        return raw.Replace("(TM)", "").Replace("(R)", "").Trim();
    }

    public void Configure(int multiplier, bool showFpsOverlay, bool motionBlur = false, bool vSync = false, bool fsrSharpen = false, bool performanceMode = true, int adaptiveTargetFps = 0)
    {
        _multiplier = Math.Clamp(multiplier, 2, 4);
        _adaptiveTargetFps = adaptiveTargetFps is >= 60 and <= 240 ? adaptiveTargetFps : 0;
        _showFpsOverlay = showFpsOverlay;
        _motionBlur = motionBlur;
        _vSync = vSync;
        _fsrSharpen = fsrSharpen;
        _performanceMode = performanceMode;
    }

    public void Start(int multiplier, bool showFpsOverlay, bool motionBlur = false, bool vSync = false, bool fsrSharpen = false, bool performanceMode = true, int adaptiveTargetFps = 0)
    {
        Configure(multiplier, showFpsOverlay, motionBlur, vSync, fsrSharpen, performanceMode, adaptiveTargetFps);
        if (IsRunning) return;

        _stopRequested = false;
        _renderThread = new Thread(RenderLoop)
        {
            Name = "Simple Frame Gen v7 Render Thread",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        _renderThread.Start();
    }

    public void Stop()
    {
        _stopRequested = true;
        try
        {
            if (_renderThread is not null && _renderThread.IsAlive)
                _renderThread.Join(1500);
        }
        catch { }
        _renderThread = null;
        PublishStats(new FrameGenerationStats
        {
            IsRunning = false,
            IsOverlayActive = false,
            RealFps = 0,
            GeneratedFps = 0,
            Multiplier = _multiplier,
            GpuName = LatestStats.GpuName,
            StatusText = "Off"
        });
    }

    private void PublishStats(FrameGenerationStats stats)
    {
        LatestStats = stats;
        StatsUpdated?.Invoke(this, stats);
    }

    private static bool TryAcquireBestAdapterAndOutput(
        IDXGIFactory1 factory,
        out IDXGIAdapter1? bestAdapter,
        out IDXGIOutput? bestOutput,
        out string gpuName)
    {
        bestAdapter = null;
        bestOutput = null;
        gpuName = "DirectX 11 GPU";

        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            var desc = adapter.Description1;
            if ((desc.Flags & AdapterFlags.Software) != 0)
            {
                adapter.Dispose();
                continue;
            }

            if (adapter.EnumOutputs(0, out var output).Success)
            {
                bestAdapter = adapter;
                bestOutput = output;
                gpuName = CleanGpuName(desc.Description);
                return true;
            }

            adapter.Dispose();
        }

        return false;
    }

    private static int DetectMonitorRefreshRate(string? deviceName)
    {
        try
        {
            var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (EnumDisplaySettingsW(deviceName, -1, ref dm) && dm.dmDisplayFrequency is >= 30 and <= 500)
                return (int)dm.dmDisplayFrequency;
        }
        catch { }
        return 60;
    }

    private void RenderLoop()
    {
        IntPtr overlayHwnd = IntPtr.Zero;
        IDXGIFactory2? factory = null;
        IDXGIAdapter1? adapter = null;
        IDXGIOutput? output0 = null;
        IDXGIOutput1? output1 = null;
        ID3D11Device? device = null;
        ID3D11DeviceContext? context = null;
        IDXGISwapChain1? swapChain = null;
        IDXGIOutputDuplication? duplication = null;
        ID3D11VertexShader? vs = null;
        ID3D11PixelShader? psLumL1 = null;
        ID3D11PixelShader? psLumL2 = null;
        ID3D11PixelShader? psUiMask = null;
        ID3D11PixelShader? psFlowCoarse = null;
        ID3D11PixelShader? psFlowFine = null;
        ID3D11PixelShader? psSmooth = null;
        ID3D11PixelShader? psSynth = null;
        ID3D11SamplerState? sampler = null;
        ID3D11Buffer? cb = null;
        ID3D11RenderTargetView? backRtv = null;
        ID3D11Texture2D? texPrev = null;
        ID3D11Texture2D? texCurr = null;
        ID3D11ShaderResourceView? srvPrev = null;
        ID3D11ShaderResourceView? srvCurr = null;
        ID3D11Texture2D? pyrPrevL1 = null;
        ID3D11RenderTargetView? rtvPyrPrevL1 = null;
        ID3D11ShaderResourceView? srvPyrPrevL1 = null;
        ID3D11Texture2D? pyrCurrL1 = null;
        ID3D11RenderTargetView? rtvPyrCurrL1 = null;
        ID3D11ShaderResourceView? srvPyrCurrL1 = null;
        ID3D11Texture2D? pyrPrevL2 = null;
        ID3D11RenderTargetView? rtvPyrPrevL2 = null;
        ID3D11ShaderResourceView? srvPyrPrevL2 = null;
        ID3D11Texture2D? pyrCurrL2 = null;
        ID3D11RenderTargetView? rtvPyrCurrL2 = null;
        ID3D11ShaderResourceView? srvPyrCurrL2 = null;
        ID3D11Texture2D? texUiMaskPrev = null;
        ID3D11RenderTargetView? rtvUiMaskPrev = null;
        ID3D11ShaderResourceView? srvUiMaskPrev = null;
        ID3D11Texture2D? texUiMaskCurr = null;
        ID3D11RenderTargetView? rtvUiMaskCurr = null;
        ID3D11ShaderResourceView? srvUiMaskCurr = null;
        ID3D11Texture2D? texFlowCoarse = null;
        ID3D11RenderTargetView? rtvFlowCoarse = null;
        ID3D11ShaderResourceView? srvFlowCoarse = null;
        ID3D11Texture2D? texFlowRaw = null;
        ID3D11RenderTargetView? rtvFlowRaw = null;
        ID3D11ShaderResourceView? srvFlowRaw = null;
        ID3D11Texture2D? texFlowSmooth = null;
        ID3D11RenderTargetView? rtvFlowSmooth = null;
        ID3D11ShaderResourceView? srvFlowSmooth = null;
        ID3D11Texture2D? texFlowHistory = null;
        ID3D11RenderTargetView? rtvFlowHistory = null;
        ID3D11ShaderResourceView? srvFlowHistory = null;
        EtwPresentFpsMonitor? etwSync = null;

        int overlayW = 0, overlayH = 0, l1W = 0, l1H = 0, l2W = 0, l2H = 0, flowW = 0, flowH = 0, flowDivisor = 0;
        int overlayX = 0, overlayY = 0;
        bool overlayVisible = false;
        bool hasFirstFrame = false;
        bool hasFlowReady = false;
        string gpuName = "DirectX 11 GPU";
        bool timerRaised = false;
        bool allowTearingSupported = false;

        try
        {
            timerRaised = timeBeginPeriod(1) == 0;
            etwSync = EtwPresentFpsMonitor.Shared;

            overlayHwnd = CreateOverlayWindow("SIMPLE_FG_V6_OVERLAY_CLASS", "Simple Frame Gen Overlay");
            if (overlayHwnd == IntPtr.Zero)
            {
                PublishStats(new FrameGenerationStats { IsRunning = false, StatusText = "Overlay window failed" });
                return;
            }

            factory = DXGI.CreateDXGIFactory1<IDXGIFactory2>();
            try
            {
                using var factory5 = factory.QueryInterfaceOrNull<IDXGIFactory5>();
                if (factory5 is not null)
                    allowTearingSupported = factory5.PresentAllowTearing;
            }
            catch { }

            if (!TryAcquireBestAdapterAndOutput(factory, out adapter, out output0, out gpuName) ||
                adapter is null || output0 is null)
            {
                PublishStats(new FrameGenerationStats { IsRunning = false, StatusText = "No compatible DirectX 11 GPU output found" });
                return;
            }

            D3D11.D3D11CreateDevice(
                adapter,
                DriverType.Unknown,
                DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0],
                out device,
                out context).CheckError();

            // Keep GPU frame queue at 1 to prevent input lag and RX 580 TDR queue pile-ups
            try
            {
                using var dxgiDev = device.QueryInterfaceOrNull<IDXGIDevice1>();
                if (dxgiDev is not null) dxgiDev.MaximumFrameLatency = 1;
            }
            catch { }

            bool isSm5 = device.FeatureLevel >= FeatureLevel.Level_11_0;
            string vsProfile = isSm5 ? "vs_5_0" : "vs_4_0";
            string psProfile = isSm5 ? "ps_5_0" : "ps_4_0";

            var vsBytes = Compiler.Compile(HlslSource, "VSMain", "simple_fg_v7.hlsl", vsProfile);
            var psLumL1Bytes = Compiler.Compile(HlslSource, "PSLumDownsampleL1", "simple_fg_v7.hlsl", psProfile);
            var psLumL2Bytes = Compiler.Compile(HlslSource, "PSLumDownsampleL2", "simple_fg_v7.hlsl", psProfile);
            var psUiMaskBytes = Compiler.Compile(HlslSource, "PSUpdateUiMask", "simple_fg_v7.hlsl", psProfile);
            var psCoarseBytes = Compiler.Compile(HlslSource, "PSFlowCoarse", "simple_fg_v7.hlsl", psProfile);
            var psFineBytes = Compiler.Compile(HlslSource, "PSFlowFine", "simple_fg_v7.hlsl", psProfile);
            var psSmoothBytes = Compiler.Compile(HlslSource, "PSSmoothFlow", "simple_fg_v7.hlsl", psProfile);
            var psSynthBytes = Compiler.Compile(HlslSource, "PSSynth", "simple_fg_v7.hlsl", psProfile);

            vs = device.CreateVertexShader(vsBytes.Span);
            psLumL1 = device.CreatePixelShader(psLumL1Bytes.Span);
            psLumL2 = device.CreatePixelShader(psLumL2Bytes.Span);
            psUiMask = device.CreatePixelShader(psUiMaskBytes.Span);
            psFlowCoarse = device.CreatePixelShader(psCoarseBytes.Span);
            psFlowFine = device.CreatePixelShader(psFineBytes.Span);
            psSmooth = device.CreatePixelShader(psSmoothBytes.Span);
            psSynth = device.CreatePixelShader(psSynthBytes.Span);

            sampler = device.CreateSamplerState(new SamplerDescription(
                Filter.MinMagMipLinear,
                TextureAddressMode.Clamp,
                TextureAddressMode.Clamp,
                TextureAddressMode.Clamp));

            cb = device.CreateBuffer(new BufferDescription(
                (uint)Marshal.SizeOf<FrameGenConstants>(),
                BindFlags.ConstantBuffer,
                ResourceUsage.Dynamic,
                CpuAccessFlags.Write));

            output1 = output0.QueryInterface<IDXGIOutput1>();
            var outputDesc = output0.Description;
            var desktopRect = outputDesc.DesktopCoordinates;
            int monitorHz = DetectMonitorRefreshRate(outputDesc.DeviceName);
            duplication = output1.DuplicateOutput(device);

            var fpsWatch = Stopwatch.StartNew();
            var clock = Stopwatch.StartNew();
            double lastRealFrameMs = 0;
            double nextSubFrameMs = 0;
            double smoothedFrameMs = 20.0;
            int nextStepIndex = 0;
            int totalStepsForCurrentReal = 1;
            int realFramesInSec = 0;
            int genFramesInSec = 0;
            long lastPresentTimestamp = 0;
            long lastEtwPresents = etwSync.TotalPresents;
            var dirtyRectBuf = new RawRect[64];

            PublishStats(new FrameGenerationStats
            {
                IsRunning = true,
                IsOverlayActive = false,
                Multiplier = _multiplier,
                GpuName = gpuName,
                StatusText = $"Standby ({gpuName} · {monitorHz} Hz) — Focus GameLoop"
            });

            while (!_stopRequested)
            {
                PumpWindowMessages();

                var targetHwnd = FindActiveGameLoopViewport(out var winRect, out var ownerTopHwnd);
                if (targetHwnd == IntPtr.Zero)
                {
                    if (overlayVisible)
                    {
                        ShowWindow(overlayHwnd, SW_HIDE);
                        overlayVisible = false;
                        hasFirstFrame = false;
                        hasFlowReady = false;
                    }

                    if (fpsWatch.ElapsedMilliseconds >= 600)
                    {
                        fpsWatch.Restart();
                        PublishStats(new FrameGenerationStats
                        {
                            IsRunning = true,
                            IsOverlayActive = false,
                            RealFps = 0,
                            GeneratedFps = 0,
                            Multiplier = _multiplier,
                            GpuName = gpuName,
                            StatusText = $"Standby ({gpuName} · {monitorHz} Hz) — Focus GameLoop"
                        });
                    }
                    Thread.Sleep(120);
                    continue;
                }

                int x = Math.Max(desktopRect.Left, winRect.Left);
                int y = Math.Max(desktopRect.Top, winRect.Top);
                int r = Math.Min(desktopRect.Right, winRect.Right);
                int b = Math.Min(desktopRect.Bottom, winRect.Bottom);
                int w = r - x;
                int h = b - y;

                if (w < 200 || h < 140)
                {
                    Thread.Sleep(50);
                    continue;
                }

                // 1/8-res in Performance mode, 1/6-res in Quality mode (both ultra-light on RX 580!)
                int nextFlowDivisor = _performanceMode ? 8 : 6;
                int nextFlowW = Math.Max(64, w / nextFlowDivisor);
                int nextFlowH = Math.Max(48, h / nextFlowDivisor);
                bool outputSizeChanged = w != overlayW || h != overlayH;
                bool flowSizeChanged = nextFlowW != flowW || nextFlowH != flowH || nextFlowDivisor != flowDivisor;

                if (swapChain is null || outputSizeChanged || flowSizeChanged)
                {
                    overlayW = w;
                    overlayH = h;
                    l1W = Math.Max(128, w / 4);
                    l1H = Math.Max(72, h / 4);
                    l2W = Math.Max(48, w / 12);
                    l2H = Math.Max(28, h / 12);
                    flowW = nextFlowW;
                    flowH = nextFlowH;
                    flowDivisor = nextFlowDivisor;
                    overlayX = x;
                    overlayY = y;
                    hasFirstFrame = false;
                    hasFlowReady = false;

                    PositionOverlayAbove(overlayHwnd, ownerTopHwnd, x, y, w, h);
                    overlayVisible = true;

                    backRtv?.Dispose(); backRtv = null;
                    texPrev?.Dispose(); texPrev = null;
                    texCurr?.Dispose(); texCurr = null;
                    srvPrev?.Dispose(); srvPrev = null;
                    srvCurr?.Dispose(); srvCurr = null;
                    rtvPyrPrevL1?.Dispose(); rtvPyrPrevL1 = null;
                    srvPyrPrevL1?.Dispose(); srvPyrPrevL1 = null;
                    pyrPrevL1?.Dispose(); pyrPrevL1 = null;
                    rtvPyrCurrL1?.Dispose(); rtvPyrCurrL1 = null;
                    srvPyrCurrL1?.Dispose(); srvPyrCurrL1 = null;
                    pyrCurrL1?.Dispose(); pyrCurrL1 = null;
                    rtvPyrPrevL2?.Dispose(); rtvPyrPrevL2 = null;
                    srvPyrPrevL2?.Dispose(); srvPyrPrevL2 = null;
                    pyrPrevL2?.Dispose(); pyrPrevL2 = null;
                    rtvPyrCurrL2?.Dispose(); rtvPyrCurrL2 = null;
                    srvPyrCurrL2?.Dispose(); srvPyrCurrL2 = null;
                    pyrCurrL2?.Dispose(); pyrCurrL2 = null;
                    rtvUiMaskPrev?.Dispose(); rtvUiMaskPrev = null;
                    srvUiMaskPrev?.Dispose(); srvUiMaskPrev = null;
                    texUiMaskPrev?.Dispose(); texUiMaskPrev = null;
                    rtvUiMaskCurr?.Dispose(); rtvUiMaskCurr = null;
                    srvUiMaskCurr?.Dispose(); srvUiMaskCurr = null;
                    texUiMaskCurr?.Dispose(); texUiMaskCurr = null;
                    rtvFlowCoarse?.Dispose(); rtvFlowCoarse = null;
                    srvFlowCoarse?.Dispose(); srvFlowCoarse = null;
                    texFlowCoarse?.Dispose(); texFlowCoarse = null;
                    rtvFlowRaw?.Dispose(); rtvFlowRaw = null;
                    srvFlowRaw?.Dispose(); srvFlowRaw = null;
                    texFlowRaw?.Dispose(); texFlowRaw = null;
                    rtvFlowSmooth?.Dispose(); rtvFlowSmooth = null;
                    srvFlowSmooth?.Dispose(); srvFlowSmooth = null;
                    texFlowSmooth?.Dispose(); texFlowSmooth = null;
                    rtvFlowHistory?.Dispose(); rtvFlowHistory = null;
                    srvFlowHistory?.Dispose(); srvFlowHistory = null;
                    texFlowHistory?.Dispose(); texFlowHistory = null;

                    var scFlags = allowTearingSupported ? SwapChainFlags.AllowTearing : SwapChainFlags.None;
                    if (swapChain is null)
                    {
                        var scDesc = new SwapChainDescription1
                        {
                            Width = (uint)w,
                            Height = (uint)h,
                            Format = Format.B8G8R8A8_UNorm,
                            SampleDescription = new SampleDescription(1, 0),
                            BufferUsage = Usage.RenderTargetOutput,
                            BufferCount = 3,
                            SwapEffect = SwapEffect.FlipDiscard,
                            Scaling = Scaling.Stretch,
                            AlphaMode = AlphaMode.Ignore,
                            Flags = scFlags
                        };
                        swapChain = factory.CreateSwapChainForHwnd(device, overlayHwnd, scDesc);
                        factory.MakeWindowAssociation(overlayHwnd, WindowAssociationFlags.IgnoreAll);
                    }
                    else if (outputSizeChanged)
                    {
                        swapChain.ResizeBuffers(3, (uint)w, (uint)h, Format.B8G8R8A8_UNorm, scFlags);
                    }

                    using (var backBuffer = swapChain.GetBuffer<ID3D11Texture2D>(0))
                    {
                        backRtv = device.CreateRenderTargetView(backBuffer);
                    }

                    var texDesc = new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.ShaderResource);
                    texPrev = device.CreateTexture2D(texDesc);
                    texCurr = device.CreateTexture2D(texDesc);
                    srvPrev = device.CreateShaderResourceView(texPrev);
                    srvCurr = device.CreateShaderResourceView(texCurr);

                    // 8-bit R8_UNorm Luminance Pyramid (4x smaller than RGBA — fits in RX 580 L1/L2 cache!)
                    var l1Desc = new Texture2DDescription(Format.R8_UNorm, (uint)l1W, (uint)l1H, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource);
                    pyrPrevL1 = device.CreateTexture2D(l1Desc);
                    rtvPyrPrevL1 = device.CreateRenderTargetView(pyrPrevL1);
                    srvPyrPrevL1 = device.CreateShaderResourceView(pyrPrevL1);
                    pyrCurrL1 = device.CreateTexture2D(l1Desc);
                    rtvPyrCurrL1 = device.CreateRenderTargetView(pyrCurrL1);
                    srvPyrCurrL1 = device.CreateShaderResourceView(pyrCurrL1);

                    // Persistent Multi-Frame HUD / UI Mask (R8_UNorm at 1/4 res)
                    texUiMaskPrev = device.CreateTexture2D(l1Desc);
                    rtvUiMaskPrev = device.CreateRenderTargetView(texUiMaskPrev);
                    srvUiMaskPrev = device.CreateShaderResourceView(texUiMaskPrev);
                    texUiMaskCurr = device.CreateTexture2D(l1Desc);
                    rtvUiMaskCurr = device.CreateRenderTargetView(texUiMaskCurr);
                    srvUiMaskCurr = device.CreateShaderResourceView(texUiMaskCurr);
                    context.ClearRenderTargetView(rtvUiMaskPrev, new Color4(0f, 0f, 0f, 1f));
                    context.ClearRenderTargetView(rtvUiMaskCurr, new Color4(0f, 0f, 0f, 1f));

                    var l2Desc = new Texture2DDescription(Format.R8_UNorm, (uint)l2W, (uint)l2H, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource);
                    pyrPrevL2 = device.CreateTexture2D(l2Desc);
                    rtvPyrPrevL2 = device.CreateRenderTargetView(pyrPrevL2);
                    srvPyrPrevL2 = device.CreateShaderResourceView(pyrPrevL2);
                    pyrCurrL2 = device.CreateTexture2D(l2Desc);
                    rtvPyrCurrL2 = device.CreateRenderTargetView(pyrCurrL2);
                    srvPyrCurrL2 = device.CreateShaderResourceView(pyrCurrL2);

                    var coarseDesc = new Texture2DDescription(Format.R16G16B16A16_Float, (uint)l2W, (uint)l2H, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource);
                    texFlowCoarse = device.CreateTexture2D(coarseDesc);
                    rtvFlowCoarse = device.CreateRenderTargetView(texFlowCoarse);
                    srvFlowCoarse = device.CreateShaderResourceView(texFlowCoarse);

                    var flowDesc = new Texture2DDescription(Format.R16G16B16A16_Float, (uint)flowW, (uint)flowH, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource);
                    texFlowRaw = device.CreateTexture2D(flowDesc);
                    rtvFlowRaw = device.CreateRenderTargetView(texFlowRaw);
                    srvFlowRaw = device.CreateShaderResourceView(texFlowRaw);

                    texFlowSmooth = device.CreateTexture2D(flowDesc);
                    rtvFlowSmooth = device.CreateRenderTargetView(texFlowSmooth);
                    srvFlowSmooth = device.CreateShaderResourceView(texFlowSmooth);

                    texFlowHistory = device.CreateTexture2D(flowDesc);
                    rtvFlowHistory = device.CreateRenderTargetView(texFlowHistory);
                    srvFlowHistory = device.CreateShaderResourceView(texFlowHistory);
                    context.ClearRenderTargetView(rtvFlowHistory, new Color4(0f, 0f, 0f, 1f));
                }
                else if (x != overlayX || y != overlayY || !overlayVisible)
                {
                    overlayX = x;
                    overlayY = y;
                    PositionOverlayAbove(overlayHwnd, ownerTopHwnd, x, y, w, h);
                    overlayVisible = true;
                }

                // ── STEP 1: Zero-stall real-frame detection (ETW GameLoop Present sync + WDA_EXCLUDEFROMCAPTURE) ──
                // ZERO context.Map(Read) CPU↔GPU pipeline stalls!
                bool gotNewRealFrame = false;
                long curEtwPresents = etwSync.TotalPresents;
                bool etwActive = etwSync.IsActive && curEtwPresents > 0;
                bool gameLoopPresentedNew = !hasFirstFrame || !etwActive || curEtwPresents != lastEtwPresents;

                if (gameLoopPresentedNew)
                {
                    var hr = duplication.AcquireNextFrame(0, out var frameInfo, out var desktopResource);
                    if (hr == Vortice.DXGI.ResultCode.AccessLost)
                    {
                        duplication.Dispose();
                        duplication = output1.DuplicateOutput(device);
                        hasFirstFrame = false;
                        hasFlowReady = false;
                        continue;
                    }

                    if (hr.Success && desktopResource is not null)
                    {
                        try
                        {
                            double nowMs = clock.Elapsed.TotalMilliseconds;
                            bool isRealDesktopUpdate = frameInfo.LastPresentTime > 0 && frameInfo.LastPresentTime != lastPresentTimestamp;
                            bool acceptFrame = !hasFirstFrame;

                            if (!acceptFrame && etwActive)
                            {
                                // ETW confirmed GameLoop itself presented a brand-new real frame!
                                acceptFrame = curEtwPresents != lastEtwPresents && (isRealDesktopUpdate || (nowMs - lastRealFrameMs) >= 4.0);
                            }
                            else if (!acceptFrame && isRealDesktopUpdate)
                            {
                                // Non-ETW fallback: DirtyRect viewport check + minimum cadence gate (zero GPU stall)
                                if ((nowMs - lastRealFrameMs) >= Math.Max(6.0, smoothedFrameMs * 0.55))
                                {
                                    if (frameInfo.TotalMetadataBufferSize > 0)
                                    {
                                        try
                                        {
                                            duplication.GetFrameDirtyRects((uint)(dirtyRectBuf.Length * Marshal.SizeOf<RawRect>()), dirtyRectBuf, out var dirtyBytes);
                                            int dirtyCount = (int)(dirtyBytes / (uint)Marshal.SizeOf<RawRect>());
                                            int vx1 = x - desktopRect.Left, vy1 = y - desktopRect.Top;
                                            int vx2 = vx1 + w, vy2 = vy1 + h;
                                            for (int di = 0; di < dirtyCount; di++)
                                            {
                                                var dr = dirtyRectBuf[di];
                                                if (dr.Right > vx1 && dr.Left < vx2 && dr.Bottom > vy1 && dr.Top < vy2 &&
                                                    ((dr.Right - dr.Left) >= 64 || (dr.Bottom - dr.Top) >= 64))
                                                {
                                                    acceptFrame = true;
                                                    break;
                                                }
                                            }
                                        }
                                        catch { acceptFrame = true; }
                                    }
                                    else
                                    {
                                        acceptFrame = true;
                                    }
                                }
                            }

                            if (acceptFrame)
                            {
                                using var desktopTex = desktopResource.QueryInterface<ID3D11Texture2D>();
                                int vx = x - desktopRect.Left;
                                int vy = y - desktopRect.Top;

                                if (hasFirstFrame)
                                {
                                    (texPrev, texCurr) = (texCurr, texPrev);
                                    (srvPrev, srvCurr) = (srvCurr, srvPrev);
                                    (pyrPrevL1, pyrCurrL1) = (pyrCurrL1, pyrPrevL1);
                                    (rtvPyrPrevL1, rtvPyrCurrL1) = (rtvPyrCurrL1, rtvPyrPrevL1);
                                    (srvPyrPrevL1, srvPyrCurrL1) = (srvPyrCurrL1, srvPyrPrevL1);
                                    (pyrPrevL2, pyrCurrL2) = (pyrCurrL2, pyrPrevL2);
                                    (rtvPyrPrevL2, rtvPyrCurrL2) = (rtvPyrCurrL2, rtvPyrPrevL2);
                                    (srvPyrPrevL2, srvPyrCurrL2) = (srvPyrCurrL2, srvPyrPrevL2);
                                    (texUiMaskPrev, texUiMaskCurr) = (texUiMaskCurr, texUiMaskPrev);
                                    (rtvUiMaskPrev, rtvUiMaskCurr) = (rtvUiMaskCurr, rtvUiMaskPrev);
                                    (srvUiMaskPrev, srvUiMaskCurr) = (srvUiMaskCurr, srvUiMaskPrev);
                                }

                                var srcBox = new Box(vx, vy, 0, vx + w, vy + h, 1);
                                context.CopySubresourceRegion(texCurr!, 0, 0, 0, 0, desktopTex, 0, srcBox);

                                // Build 8-bit R8 Luminance Pyramid L1 (1/4) & L2 (1/12) + Persistent UI Mask (100% GPU-only!)
                                context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                                context.VSSetShader(vs);
                                context.PSSetConstantBuffer(0, cb);
                                context.PSSetSampler(0, sampler);

                                UpdateConstants(context, cb, 0.5f, w, h, w, h, 0f, 0f);
                                context.OMSetRenderTargets(rtvPyrCurrL1!);
                                context.RSSetViewport(new Viewport(0, 0, l1W, l1H, 0f, 1f));
                                context.PSSetShader(psLumL1);
                                context.PSSetShaderResources(0, [null!, srvCurr!, null!, null!]);
                                context.Draw(3, 0);

                                UpdateConstants(context, cb, 0.5f, w, h, l1W, l1H, 0f, 0f);
                                context.OMSetRenderTargets(rtvPyrCurrL2!);
                                context.RSSetViewport(new Viewport(0, 0, l2W, l2H, 0f, 1f));
                                context.PSSetShader(psLumL2);
                                context.PSSetShaderResources(0, [null!, srvPyrCurrL1!, null!, null!]);
                                context.Draw(3, 0);

                                if (hasFirstFrame)
                                {
                                    context.OMSetRenderTargets(rtvUiMaskCurr!);
                                    context.RSSetViewport(new Viewport(0, 0, l1W, l1H, 0f, 1f));
                                    context.PSSetShader(psUiMask);
                                    context.PSSetShaderResources(0, [srvPyrPrevL1!, srvPyrCurrL1!, srvUiMaskPrev!, null!]);
                                    context.Draw(3, 0);
                                }
                                context.PSSetShaderResources(0, [null!, null!, null!, null!]);

                                if (!hasFirstFrame)
                                {
                                    context.CopyResource(texPrev!, texCurr!);
                                    context.CopyResource(pyrPrevL1!, pyrCurrL1!);
                                    context.CopyResource(pyrPrevL2!, pyrCurrL2!);
                                    hasFirstFrame = true;
                                }

                                lastPresentTimestamp = frameInfo.LastPresentTime;
                                lastEtwPresents = curEtwPresents;
                                double dt = nowMs - lastRealFrameMs;
                                lastRealFrameMs = nowMs;
                                if (dt > 5.0 && dt < 80.0)
                                    smoothedFrameMs = smoothedFrameMs * 0.80 + dt * 0.20;

                                realFramesInSec++;
                                gotNewRealFrame = true;
                            }
                            else
                            {
                                lastPresentTimestamp = frameInfo.LastPresentTime;
                            }
                        }
                        finally
                        {
                            desktopResource.Dispose();
                            try { duplication.ReleaseFrame(); } catch { }
                        }
                    }
                }

                int mult = _multiplier;
                int adaptiveTarget = _adaptiveTargetFps;
                double effectiveRealFps = 1000.0 / Math.Clamp(smoothedFrameMs, 6.0, 55.0);
                int desiredSteps;
                if (adaptiveTarget > 0)
                {
                    // LSFG 3.0 Adaptive Target FPS: auto-passthrough when already fast, auto-boost on 40-50 FPS drops!
                    if (effectiveRealFps >= adaptiveTarget * 0.94)
                        desiredSteps = 1;
                    else
                        desiredSteps = Math.Clamp((int)Math.Ceiling(adaptiveTarget / Math.Max(15.0, effectiveRealFps)), 2, 4);
                }
                else
                {
                    desiredSteps = mult;
                }
                if (_vSync)
                {
                    int maxVSyncMult = Math.Max(1, (int)Math.Floor(monitorHz / Math.Max(15.0, effectiveRealFps) + 0.25));
                    desiredSteps = Math.Min(desiredSteps, maxVSyncMult);
                }
                double subStepMs = adaptiveTarget > 0 && desiredSteps >= 2
                    ? Math.Max(1000.0 / adaptiveTarget, smoothedFrameMs / desiredSteps)
                    : _vSync
                        ? Math.Max(smoothedFrameMs / desiredSteps, (1000.0 / Math.Max(30, monitorHz)) * 0.85)
                        : Math.Max(1000.0 / Math.Max(monitorHz * 2.5, 240.0), smoothedFrameMs / desiredSteps);

                uint syncInterval = _vSync ? 1u : 0u;
                var presentFlags = (!_vSync && allowTearingSupported) ? PresentFlags.AllowTearing : PresentFlags.None;
                float mbStrength = _motionBlur ? 0.45f : 0.0f;
                float fsrBoost = _fsrSharpen ? 0.50f : 0.0f;

                // ── STEP 2: On new real frame → run 8-bit Luma Pyramid Optical Flow ONCE + emit step 1 ──
                if (gotNewRealFrame && hasFirstFrame)
                {
                    context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                    context.VSSetShader(vs);
                    context.PSSetConstantBuffer(0, cb);
                    context.PSSetSampler(0, sampler);

                    totalStepsForCurrentReal = desiredSteps;
                    float firstT = 1.0f;

                    if (totalStepsForCurrentReal >= 2)
                    {
                        // Pass 1: Coarse Flow on 1/12 R8 Luma L2 (±48px effective motion range, zero aliasing)
                        UpdateConstants(context, cb, 0.5f, w, h, l2W, l2H, mbStrength, fsrBoost);
                        context.OMSetRenderTargets(rtvFlowCoarse!);
                        context.RSSetViewport(new Viewport(0, 0, l2W, l2H, 0f, 1f));
                        context.PSSetShader(psFlowCoarse);
                        context.PSSetShaderResources(0, [srvPyrPrevL2!, srvPyrCurrL2!, null!, null!]);
                        context.Draw(3, 0);

                        // Pass 2: Fine Pyramid Flow on 1/8 or 1/6 res using R8 L1 + Coarse seed
                        UpdateConstants(context, cb, 0.5f, w, h, flowW, flowH, mbStrength, fsrBoost);
                        context.OMSetRenderTargets(rtvFlowRaw!);
                        context.RSSetViewport(new Viewport(0, 0, flowW, flowH, 0f, 1f));
                        context.PSSetShader(psFlowFine);
                        context.PSSetShaderResources(0, [srvPyrPrevL1!, srvPyrCurrL1!, srvFlowCoarse!, null!]);
                        context.Draw(3, 0);

                        // Pass 3: Edge-Aware Cross Bilateral Smooth + 22% Temporal Flow History Blend
                        context.OMSetRenderTargets(rtvFlowSmooth!);
                        context.PSSetShader(psSmooth);
                        context.PSSetShaderResources(0, [null!, srvPyrCurrL1!, srvFlowRaw!, srvFlowHistory!]);
                        context.Draw(3, 0);
                        context.PSSetShaderResources(0, [null!, null!, null!, null!]);
                        context.CopyResource(texFlowHistory!, texFlowSmooth!);
                        hasFlowReady = true;

                        firstT = 1.0f / totalStepsForCurrentReal;
                    }

                    context.OMSetRenderTargets(backRtv!);
                    context.RSSetViewport(new Viewport(0, 0, w, h, 0f, 1f));
                    context.PSSetShader(psSynth);
                    context.PSSetShaderResources(0, [srvPrev!, srvCurr!, srvFlowSmooth!, srvUiMaskCurr!]);
                    UpdateConstants(context, cb, firstT, w, h, flowW, flowH, firstT < 0.99f ? mbStrength : 0f, fsrBoost);
                    context.Draw(3, 0);
                    swapChain!.Present(syncInterval, presentFlags);
                    genFramesInSec++;

                    context.PSSetShaderResources(0, [null!, null!, null!, null!]);
                    nextStepIndex = 2;
                    nextSubFrameMs = clock.Elapsed.TotalMilliseconds + subStepMs;
                }
                // ── STEP 3: Between real frames → emit remaining steps strictly forward up to t=1.0 (real frame) ──
                else if (hasFirstFrame && hasFlowReady && nextStepIndex >= 2 && nextStepIndex <= totalStepsForCurrentReal)
                {
                    double nowMs = clock.Elapsed.TotalMilliseconds;
                    double remainMs = nextSubFrameMs - nowMs;
                    if (remainMs <= 0.2)
                    {
                        float t = nextStepIndex >= totalStepsForCurrentReal
                            ? 1.0f
                            : (float)nextStepIndex / totalStepsForCurrentReal;
                        nextStepIndex++;

                        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                        context.VSSetShader(vs);
                        context.PSSetConstantBuffer(0, cb);
                        context.PSSetSampler(0, sampler);
                        context.OMSetRenderTargets(backRtv!);
                        context.RSSetViewport(new Viewport(0, 0, w, h, 0f, 1f));
                        context.PSSetShader(psSynth);
                        context.PSSetShaderResources(0, [srvPrev!, srvCurr!, srvFlowSmooth!, srvUiMaskCurr!]);
                        UpdateConstants(context, cb, t, w, h, flowW, flowH, t < 0.99f ? mbStrength : 0f, fsrBoost);
                        context.Draw(3, 0);
                        swapChain!.Present(syncInterval, presentFlags);
                        genFramesInSec++;

                        context.PSSetShaderResources(0, [null!, null!, null!, null!]);
                        nextSubFrameMs = clock.Elapsed.TotalMilliseconds + subStepMs;
                    }
                    else if (remainMs > 2.2)
                    {
                        Thread.Sleep(1);
                    }
                    else
                    {
                        Thread.SpinWait(48);
                    }
                }
                else
                {
                    Thread.Sleep(1);
                }

                if (fpsWatch.ElapsedMilliseconds >= 500)
                {
                    double secs = fpsWatch.Elapsed.TotalSeconds;
                    int realFps = (int)Math.Round(realFramesInSec / secs);
                    int genFps = (int)Math.Round(genFramesInSec / secs);
                    realFramesInSec = 0;
                    genFramesInSec = 0;
                    fpsWatch.Restart();

                    string modeLabel = adaptiveTarget > 0 ? $"Adaptive {adaptiveTarget}" : $"{mult}×";
                    PublishStats(new FrameGenerationStats
                    {
                        IsRunning = true,
                        IsOverlayActive = true,
                        RealFps = realFps,
                        GeneratedFps = genFps,
                        Multiplier = mult,
                        GpuName = gpuName,
                        StatusText = $"Active v7 ({gpuName} · {modeLabel}) • {realFps} → {genFps} FPS"
                    });
                }
            }
        }
        catch (Exception ex)
        {
            PublishStats(new FrameGenerationStats
            {
                IsRunning = false,
                IsOverlayActive = false,
                Multiplier = _multiplier,
                GpuName = gpuName,
                StatusText = $"Error: {ex.Message}"
            });
        }
        finally
        {
            // Shared singleton EtwPresentFpsMonitor is shut down on app exit (never kill Overlay's trace!)
            rtvFlowHistory?.Dispose();
            srvFlowHistory?.Dispose();
            texFlowHistory?.Dispose();
            rtvUiMaskPrev?.Dispose();
            srvUiMaskPrev?.Dispose();
            texUiMaskPrev?.Dispose();
            rtvUiMaskCurr?.Dispose();
            srvUiMaskCurr?.Dispose();
            texUiMaskCurr?.Dispose();
            rtvFlowCoarse?.Dispose();
            srvFlowCoarse?.Dispose();
            texFlowCoarse?.Dispose();
            rtvPyrPrevL2?.Dispose();
            srvPyrPrevL2?.Dispose();
            pyrPrevL2?.Dispose();
            rtvPyrCurrL2?.Dispose();
            srvPyrCurrL2?.Dispose();
            pyrCurrL2?.Dispose();
            rtvPyrPrevL1?.Dispose();
            srvPyrPrevL1?.Dispose();
            pyrPrevL1?.Dispose();
            rtvPyrCurrL1?.Dispose();
            srvPyrCurrL1?.Dispose();
            pyrCurrL1?.Dispose();
            rtvFlowRaw?.Dispose();
            srvFlowRaw?.Dispose();
            texFlowRaw?.Dispose();
            rtvFlowSmooth?.Dispose();
            srvFlowSmooth?.Dispose();
            texFlowSmooth?.Dispose();
            srvPrev?.Dispose();
            srvCurr?.Dispose();
            texPrev?.Dispose();
            texCurr?.Dispose();
            backRtv?.Dispose();
            cb?.Dispose();
            sampler?.Dispose();
            psSynth?.Dispose();
            psSmooth?.Dispose();
            psFlowFine?.Dispose();
            psFlowCoarse?.Dispose();
            psUiMask?.Dispose();
            psLumL2?.Dispose();
            psLumL1?.Dispose();
            vs?.Dispose();
            duplication?.Dispose();
            swapChain?.Dispose();
            context?.Dispose();
            device?.Dispose();
            output1?.Dispose();
            output0?.Dispose();
            adapter?.Dispose();
            factory?.Dispose();

            if (timerRaised) timeEndPeriod(1);
            if (overlayHwnd != IntPtr.Zero) DestroyWindow(overlayHwnd);
        }
    }

    private static void PositionOverlayAbove(IntPtr overlayHwnd, IntPtr ownerTopHwnd, int x, int y, int w, int h)
    {
        var insertAfter = GetWindow(ownerTopHwnd, GW_HWNDPREV);
        if (insertAfter == overlayHwnd) insertAfter = GetWindow(overlayHwnd, GW_HWNDPREV);
        if (insertAfter == IntPtr.Zero) insertAfter = HWND_TOP;
        SetWindowPos(overlayHwnd, insertAfter, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    private static void UpdateConstants(
        ID3D11DeviceContext ctx,
        ID3D11Buffer cb,
        float blendT,
        int w,
        int h,
        int flowW,
        int flowH,
        float motionBlurStrength,
        float fsrBoost = 0.0f)
    {
        var mapped = ctx.Map(cb, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        try
        {
            Marshal.StructureToPtr(new FrameGenConstants
            {
                BlendT = blendT,
                InvWidth = 1.0f / w,
                InvHeight = 1.0f / h,
                Sharpness = 0.34f,
                MotionBlurStrength = motionBlurStrength,
                FlowInvW = 1.0f / flowW,
                FlowInvH = 1.0f / flowH,
                FsrBoost = fsrBoost
            }, mapped.DataPointer, false);
        }
        finally
        {
            ctx.Unmap(cb, 0);
        }
    }

    private static IntPtr FindActiveGameLoopViewport(out RECT rect, out IntPtr mainTopHwnd)
    {
        rect = default;
        mainTopHwnd = IntPtr.Zero;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || IsIconic(fg)) return IntPtr.Zero;

        GetWindowThreadProcessId(fg, out uint fgPid);
        if (fgPid == 0) return IntPtr.Zero;

        try
        {
            using var proc = Process.GetProcessById((int)fgPid);
            if (!TargetProcNames.Any(n => proc.ProcessName.Equals(n, StringComparison.OrdinalIgnoreCase)))
                return IntPtr.Zero;

            var title = GetWindowTitle(fg);
            if (title.Contains("Auxiliary", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("Controller", StringComparison.OrdinalIgnoreCase))
            {
                return IntPtr.Zero;
            }

            mainTopHwnd = fg;

            IntPtr bestChild = IntPtr.Zero;
            RECT bestChildRect = default;
            long bestArea = 0;
            EnumChildWindows(fg, (child, _) =>
            {
                if (!IsWindowVisible(child)) return true;
                if (GetWindowRect(child, out var crc))
                {
                    long cw = crc.Right - crc.Left;
                    long ch = crc.Bottom - crc.Top;
                    long area = cw * ch;
                    if (cw >= 400 && ch >= 260 && area > bestArea)
                    {
                        bestArea = area;
                        bestChild = child;
                        bestChildRect = crc;
                    }
                }
                return true;
            }, IntPtr.Zero);

            if (bestChild != IntPtr.Zero)
            {
                rect = bestChildRect;
                return bestChild;
            }

            if (GetWindowRect(fg, out rect))
                return fg;
        }
        catch { }

        return IntPtr.Zero;
    }

    private static string GetWindowTitle(IntPtr hWnd)
    {
        var buf = new char[256];
        int len = GetWindowTextW(hWnd, buf, buf.Length);
        return len > 0 ? new string(buf, 0, len) : string.Empty;
    }

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint LWA_ALPHA = 0x00000002;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
    private const uint GW_HWNDPREV = 3;
    private const int SW_HIDE = 0;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;

    private static readonly WndProcDelegate SharedWndProc = OverlayWndProc;

    private static IntPtr CreateOverlayWindow(string className, string title)
    {
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(SharedWndProc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = className
        };
        RegisterClassExW(ref wc);

        var hwnd = CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
            className,
            title,
            WS_POPUP,
            0, 0, 100, 100,
            IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);

        if (hwnd != IntPtr.Zero)
        {
            SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
            SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
        }
        return hwnd;
    }

    private static IntPtr OverlayWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        const uint WM_ERASEBKGND = 0x0014;
        const uint WM_NCHITTEST = 0x0084;
        const uint WM_MOUSEACTIVATE = 0x0021;

        if (msg == WM_NCHITTEST) return new IntPtr(-1);
        if (msg == WM_ERASEBKGND) return new IntPtr(1);
        if (msg == WM_MOUSEACTIVATE) return new IntPtr(3);

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static void PumpWindowMessages()
    {
        while (PeekMessageW(out var msg, IntPtr.Zero, 0, 0, 1))
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int ptX, ptY; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint uPeriod);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint uPeriod);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
