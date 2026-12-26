// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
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
/// DirectX 11 desktop-duplication optical-flow interpolation layer for the Simple app.
/// Architecture:
///   Pass 1: Computes a reduced-resolution motion field; performance mode uses a smaller field.
///   Pass 2 (1/4-Res Smooth): 3x3 spatial coherence filter eliminates per-pixel texture tearing/garbling
///   Pass 3 (Full-Res Synth): Ultra-fast 3-tap coherent bidirectional warp + static HUD lock + optional motion blur
/// Works on AMD Radeon, NVIDIA GeForce, and Intel Arc/UHD/Iris Xe GPUs.
/// </summary>
public sealed class FrameGenerationEngine : IDisposable
{
    private Thread? _renderThread;
    private volatile bool _stopRequested;
    private volatile int _multiplier = 2;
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

    // ──────────────────────────────────────────────────────────────────────────
    // The embedded shader is compressed to keep the app resources compact.
    // ──────────────────────────────────────────────────────────────────────────
    private const string ProtectedHlslPayload =
        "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";

    private static string GetProtectedHlslSource()
    {
        var data = Convert.FromBase64String(ProtectedHlslPayload);
        ReadOnlySpan<byte> key = [0x54, 0x41, 0x43, 0x53, 0x74, 0x75, 0x64, 0x69, 0x6F, 0x56, 0x34, 0xA7, 0x3C, 0x9E, 0x1B, 0xD2];
        for (int i = 0; i < data.Length; i++)
            data[i] = (byte)(data[i] ^ key[i % key.Length] ^ ((i * 31) & 0xFF));

        using var ms = new MemoryStream(data);
        using var ds = new DeflateStream(ms, CompressionMode.Decompress);
        using var sr = new StreamReader(ds, Encoding.UTF8);
        return sr.ReadToEnd();
    }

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
        public string Vendor { get; init; } = "GPU"; // AMD | NVIDIA | Intel | GPU
        public string GpuName { get; init; } = "DirectX GPU";
        public uint VendorId { get; init; }
        public uint DeviceId { get; init; }
        public string RecommendedUpscalerTag { get; init; } = "FSR"; // FSR | NIS | CAS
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

    public void Configure(int multiplier, bool showFpsOverlay, bool motionBlur = false, bool vSync = false, bool fsrSharpen = false, bool performanceMode = true)
    {
        _multiplier = Math.Clamp(multiplier, 2, 4);
        _showFpsOverlay = showFpsOverlay;
        _motionBlur = motionBlur;
        _vSync = vSync;
        _fsrSharpen = fsrSharpen;
        _performanceMode = performanceMode;
    }

    public void Start(int multiplier, bool showFpsOverlay, bool motionBlur = false, bool vSync = false, bool fsrSharpen = false, bool performanceMode = true)
    {
        Configure(multiplier, showFpsOverlay, motionBlur, vSync, fsrSharpen, performanceMode);
        if (IsRunning) return;

        _stopRequested = false;
        _renderThread = new Thread(RenderLoop)
        {
            Name = "Simple Frame Gen v4 Render Thread",
            IsBackground = true,
            Priority = ThreadPriority.Normal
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
        ID3D11PixelShader? psFlow = null;
        ID3D11PixelShader? psSmooth = null;
        ID3D11PixelShader? psSynth = null;
        ID3D11SamplerState? sampler = null;
        ID3D11Buffer? cb = null;
        ID3D11RenderTargetView? backRtv = null;
        ID3D11Texture2D? texPrev = null;
        ID3D11Texture2D? texCurr = null;
        ID3D11ShaderResourceView? srvPrev = null;
        ID3D11ShaderResourceView? srvCurr = null;

        // Quarter-res smooth flow render targets
        ID3D11Texture2D? texFlowRaw = null;
        ID3D11RenderTargetView? rtvFlowRaw = null;
        ID3D11ShaderResourceView? srvFlowRaw = null;
        ID3D11Texture2D? texFlowSmooth = null;
        ID3D11RenderTargetView? rtvFlowSmooth = null;
        ID3D11ShaderResourceView? srvFlowSmooth = null;

        int overlayW = 0, overlayH = 0, flowW = 0, flowH = 0, flowDivisor = 0;
        int overlayX = 0, overlayY = 0;
        bool overlayVisible = false;
        bool hasFirstFrame = false;
        string gpuName = "DirectX 11 GPU";
        bool timerRaised = false;

        try
        {
            // Raise Windows multimedia timer to 1ms so sub-frame pacing never stalls on 15.6ms ticks!
            timerRaised = timeBeginPeriod(1) == 0;

            overlayHwnd = CreateOverlayWindow("SIMPLE_FG_V4_OVERLAY_CLASS", "Simple Frame Gen Overlay");
            if (overlayHwnd == IntPtr.Zero)
            {
                PublishStats(new FrameGenerationStats { IsRunning = false, StatusText = "Overlay window failed" });
                return;
            }

            factory = DXGI.CreateDXGIFactory1<IDXGIFactory2>();

            if (!TryAcquireBestAdapterAndOutput(factory, out adapter, out output0, out gpuName) ||
                adapter is null || output0 is null)
            {
                PublishStats(new FrameGenerationStats { IsRunning = false, StatusText = "No compatible DirectX 11 GPU output found" });
                return;
            }

            // Support High/Mid-end DX11/DX12 GPUs (SM 5.0) AND older Low-end DX10/10.1 GPUs (SM 4.0) with zero downgrade!
            D3D11.D3D11CreateDevice(
                adapter,
                DriverType.Unknown,
                DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0],
                out device,
                out context).CheckError();

            bool isSm5 = device.FeatureLevel >= FeatureLevel.Level_11_0;
            string vsProfile = isSm5 ? "vs_5_0" : "vs_4_0";
            string psProfile = isSm5 ? "ps_5_0" : "ps_4_0";

            string hlsl = GetProtectedHlslSource();
            var vsBytes = Compiler.Compile(hlsl, "VSMain", "tac_fg_v4.hlsl", vsProfile);
            var psFlowBytes = Compiler.Compile(hlsl, "PSFlow", "tac_fg_v4.hlsl", psProfile);
            var psSmoothBytes = Compiler.Compile(hlsl, "PSSmoothFlow", "tac_fg_v4.hlsl", psProfile);
            var psSynthBytes = Compiler.Compile(hlsl, "PSSynth", "tac_fg_v4.hlsl", psProfile);

            vs = device.CreateVertexShader(vsBytes.Span);
            psFlow = device.CreatePixelShader(psFlowBytes.Span);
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
            var desktopRect = output0.Description.DesktopCoordinates;
            duplication = output1.DuplicateOutput(device);

            var fpsWatch = Stopwatch.StartNew();
            var frameWatch = Stopwatch.StartNew();
            int realFramesInSec = 0;
            int genFramesInSec = 0;
            double smoothedFrameMs = 16.6;

            PublishStats(new FrameGenerationStats
            {
                IsRunning = true,
                IsOverlayActive = false,
                Multiplier = _multiplier,
                GpuName = gpuName,
                StatusText = $"Standby ({gpuName}) — Focus GameLoop"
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
                            StatusText = $"Standby ({gpuName}) — Focus GameLoop"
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

                int nextFlowDivisor = _performanceMode ? 8 : 4;
                int nextFlowW = Math.Max(64, w / nextFlowDivisor);
                int nextFlowH = Math.Max(48, h / nextFlowDivisor);
                bool outputSizeChanged = w != overlayW || h != overlayH;
                bool flowSizeChanged = nextFlowW != flowW || nextFlowH != flowH || nextFlowDivisor != flowDivisor;
                if (swapChain is null || outputSizeChanged || flowSizeChanged)
                {
                    overlayW = w;
                    overlayH = h;
                    flowW = nextFlowW;
                    flowH = nextFlowH;
                    flowDivisor = nextFlowDivisor;
                    overlayX = x;
                    overlayY = y;
                    hasFirstFrame = false;

                    var insertAfter = GetWindow(ownerTopHwnd, GW_HWNDPREV);
                    if (insertAfter == overlayHwnd) insertAfter = GetWindow(overlayHwnd, GW_HWNDPREV);
                    if (insertAfter == IntPtr.Zero) insertAfter = HWND_TOP;
                    SetWindowPos(overlayHwnd, insertAfter, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                    overlayVisible = true;

                    backRtv?.Dispose(); backRtv = null;
                    texPrev?.Dispose(); texPrev = null;
                    texCurr?.Dispose(); texCurr = null;
                    srvPrev?.Dispose(); srvPrev = null;
                    srvCurr?.Dispose(); srvCurr = null;
                    rtvFlowRaw?.Dispose(); rtvFlowRaw = null;
                    srvFlowRaw?.Dispose(); srvFlowRaw = null;
                    texFlowRaw?.Dispose(); texFlowRaw = null;
                    rtvFlowSmooth?.Dispose(); rtvFlowSmooth = null;
                    srvFlowSmooth?.Dispose(); srvFlowSmooth = null;
                    texFlowSmooth?.Dispose(); texFlowSmooth = null;

                    // Keep SwapChainFlags.None on windowed DWM overlay so WDA_EXCLUDEFROMCAPTURE never flickers!
                    var scFlags = SwapChainFlags.None;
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

                    var flowDesc = new Texture2DDescription(
                        Format.R16G16B16A16_Float,
                        (uint)flowW,
                        (uint)flowH,
                        1,
                        1,
                        BindFlags.RenderTarget | BindFlags.ShaderResource);

                    texFlowRaw = device.CreateTexture2D(flowDesc);
                    rtvFlowRaw = device.CreateRenderTargetView(texFlowRaw);
                    srvFlowRaw = device.CreateShaderResourceView(texFlowRaw);

                    texFlowSmooth = device.CreateTexture2D(flowDesc);
                    rtvFlowSmooth = device.CreateRenderTargetView(texFlowSmooth);
                    srvFlowSmooth = device.CreateShaderResourceView(texFlowSmooth);
                }
                else if (x != overlayX || y != overlayY || !overlayVisible)
                {
                    overlayX = x;
                    overlayY = y;
                    var insertAfter = GetWindow(ownerTopHwnd, GW_HWNDPREV);
                    if (insertAfter == overlayHwnd) insertAfter = GetWindow(overlayHwnd, GW_HWNDPREV);
                    if (insertAfter == IntPtr.Zero) insertAfter = HWND_TOP;
                    SetWindowPos(overlayHwnd, insertAfter, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                    overlayVisible = true;
                }

                var hr = duplication.AcquireNextFrame(8, out var frameInfo, out var desktopResource);
                if (hr == Vortice.DXGI.ResultCode.WaitTimeout)
                    continue;

                if (hr == Vortice.DXGI.ResultCode.AccessLost)
                {
                    duplication.Dispose();
                    duplication = output1.DuplicateOutput(device);
                    hasFirstFrame = false;
                    continue;
                }

                if (hr.Failure || desktopResource is null)
                {
                    Thread.Sleep(2);
                    continue;
                }

                // Skip pointer-only / non-image desktop updates (prevents duplicate-frame stutter & fake FPS!)
                if (hasFirstFrame && frameInfo.AccumulatedFrames == 0 && frameInfo.LastPresentTime == 0)
                {
                    desktopResource.Dispose();
                    try { duplication.ReleaseFrame(); } catch { }
                    continue;
                }

                try
                {
                    using (desktopResource)
                    using (var desktopTex = desktopResource.QueryInterface<ID3D11Texture2D>())
                    {
                        if (hasFirstFrame)
                        {
                            (texPrev, texCurr) = (texCurr, texPrev);
                            (srvPrev, srvCurr) = (srvCurr, srvPrev);
                        }

                        var srcBox = new Box(
                            x - desktopRect.Left,
                            y - desktopRect.Top,
                            0,
                            (x - desktopRect.Left) + w,
                            (y - desktopRect.Top) + h,
                            1);
                        context.CopySubresourceRegion(texCurr!, 0, 0, 0, 0, desktopTex, 0, srcBox);

                        if (!hasFirstFrame)
                        {
                            context.CopyResource(texPrev!, texCurr!);
                            hasFirstFrame = true;
                        }
                    }
                }
                finally
                {
                    try { duplication.ReleaseFrame(); } catch { }
                }

                double dt = frameWatch.Elapsed.TotalMilliseconds;
                frameWatch.Restart();
                if (dt > 3.0 && dt < 60.0)
                    smoothedFrameMs = smoothedFrameMs * 0.8 + dt * 0.2;

                realFramesInSec++;
                int mult = _multiplier;

                // Compute Smooth Flow Field ONCE per real frame (at 1/4 res → super light on RX 580!)
                UpdateConstants(context, cb, 0.5f, w, h, flowW, flowH, _motionBlur ? 0.65f : 0.0f);
                context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                context.VSSetShader(vs);
                context.PSSetConstantBuffer(0, cb);
                context.PSSetSampler(0, sampler);

                // Pass 1: 1/4-Res Optical Flow
                context.OMSetRenderTargets(rtvFlowRaw!);
                context.RSSetViewport(new Viewport(0, 0, flowW, flowH, 0f, 1f));
                context.PSSetShader(psFlow);
                context.PSSetShaderResources(0, [srvPrev!, srvCurr!, null!]);
                context.Draw(3, 0);

                // Pass 2: Edge-Aware Bilateral 3x3 Spatial Flow Smoothing (eliminates character/gun halo!)
                context.OMSetRenderTargets(rtvFlowSmooth!);
                context.PSSetShader(psSmooth);
                context.PSSetShaderResources(0, [null!, srvCurr!, srvFlowRaw!]);
                context.Draw(3, 0);

                // Pass 3: Full-Res Real-Frame-Matched Synthesis + CAS Sharpening
                double subStepMs = Math.Clamp(smoothedFrameMs / mult, 0.5, 11.0);
                uint syncInterval = _vSync ? 1u : 0u;
                var presentFlags = PresentFlags.None;
                float mbStrength = _motionBlur ? 0.60f : 0.0f;
                float fsrBoost = _fsrSharpen ? 0.55f : 0.0f;

                context.OMSetRenderTargets(backRtv!);
                context.RSSetViewport(new Viewport(0, 0, w, h, 0f, 1f));
                context.PSSetShader(psSynth);
                context.PSSetShaderResources(0, [srvPrev!, srvCurr!, srvFlowSmooth!]);

                for (int step = 1; step <= mult; step++)
                {
                    if (_stopRequested) break;

                    float t = (float)step / mult;
                    UpdateConstants(context, cb, t, w, h, flowW, flowH, mbStrength, fsrBoost);
                    context.Draw(3, 0);
                    swapChain!.Present(syncInterval, presentFlags);
                    genFramesInSec++;

                    if (step < mult && !_vSync)
                    {
                        PreciseWaitMs(subStepMs * 0.72);
                    }
                }

                // Unbind SRVs cleanly before next frame's RTV write
                context.PSSetShaderResources(0, [null!, null!, null!]);

                if (fpsWatch.ElapsedMilliseconds >= 500)
                {
                    double secs = fpsWatch.Elapsed.TotalSeconds;
                    int realFps = (int)Math.Round(realFramesInSec / secs);
                    int genFps = (int)Math.Round(genFramesInSec / secs);
                    realFramesInSec = 0;
                    genFramesInSec = 0;
                    fpsWatch.Restart();

                    PublishStats(new FrameGenerationStats
                    {
                        IsRunning = true,
                        IsOverlayActive = true,
                        RealFps = realFps,
                        GeneratedFps = genFps,
                        Multiplier = mult,
                        GpuName = gpuName,
                        StatusText = $"Active ({gpuName}) • {realFps} → {genFps} FPS ({mult}x)"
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
            psFlow?.Dispose();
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
                Sharpness = 0.34f, // Real-frame-matched CAS crispness on interpolated frames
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

    private static void PreciseWaitMs(double ms)
    {
        if (ms <= 0.5) return;
        var sw = Stopwatch.StartNew();
        if (ms > 2.5)
            Thread.Sleep((int)(ms - 1.5));
        while (sw.Elapsed.TotalMilliseconds < ms)
            Thread.SpinWait(40);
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

            // Lock to inner Android render canvas so Frame Gen never overlays titlebars/sidebars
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

    // ──────────────────────────────────────────────────────────────────────────
    // Win32 Capture-Excluded Click-Through Overlay Window
    // ──────────────────────────────────────────────────────────────────────────
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOPMOST = 0x00000008;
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

        // Use a click-through desktop overlay that follows the GameLoop viewport.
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

        if (msg == WM_NCHITTEST)
            return new IntPtr(-1); // HTTRANSPARENT: 100% click-through & cursor-transparent (fixes spinning loading cursor!)

        if (msg == WM_ERASEBKGND)
            return new IntPtr(1); // Prevent GDI background erase flicker

        if (msg == WM_MOUSEACTIVATE)
            return new IntPtr(3); // MA_NOACTIVATE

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
