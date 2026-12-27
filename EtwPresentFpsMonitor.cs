// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Simple;

/// <summary>
/// Shared singleton zero-ADB, zero-injection live FPS monitor using Windows Event Tracing (ETW) kernel Present events
/// (PresentMon's exact method).
///
/// Key fixes for GameLoop Beta v7.0 (GfxStream Vulkan):
/// - Single shared ETW session across Overlay &amp; Frame Generation (never kills each other's trace session!).
/// - Tracks Present timestamps PER (ProcessId, Provider) bucket and automatically locks onto the dominant
///   high-rate render stream (e.g. GLABoxHeadless.exe DxgKrnl Vulkan @ 77–120 FPS) instead of being fooled
///   by GameLoopEmulator.exe's slower Qt UI DXGI repaints (~30 FPS)!
/// </summary>
internal sealed class EtwPresentFpsMonitor : IDisposable
{
    private static readonly object SharedLock = new();
    private static EtwPresentFpsMonitor? _shared;

    public static EtwPresentFpsMonitor Shared
    {
        get
        {
            lock (SharedLock)
            {
                if (_shared is null || _shared._disposed)
                    _shared = new EtwPresentFpsMonitor();
                return _shared;
            }
        }
    }

    public static void ShutdownShared()
    {
        lock (SharedLock)
        {
            _shared?.Dispose();
            _shared = null;
        }
    }

    private const string SessionName = "SimpleGameLoopLiveFps";
    private const uint EventTraceControlStop = 1;
    private const uint EventTraceRealTimeMode = 0x00000100;
    private const uint ProcessTraceModeRealTime = 0x00000100;
    private const uint ProcessTraceModeEventRecord = 0x10000000;
    private const uint WnodeFlagTracedGuid = 0x00020000;
    private const uint EventControlCodeEnableProvider = 1;
    private const byte TraceLevelInformation = 4;

    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid DxgKrnlProviderGuid = new("802EC45A-1E99-4B83-9920-87C98277BA9D");

    private static readonly string[] RenderProcessNames =
    {
        "GLABoxHeadless",
        "GameLoopVm",
        "GameLoopEmulator",
        "AndroidEmulatorEx",
        "AndroidEmulatorEn",
        "AndroidEmulator",
        "aow_exe"
    };

    private sealed class StreamBucket
    {
        public readonly Queue<long> Timestamps = new(256);
        public long TotalCount;
    }

    private readonly object _sync = new();
    private readonly Dictionary<ulong, StreamBucket> _buckets = new();
    private volatile HashSet<uint> _targetPids = new();
    private long _lastPidRefreshTicks;
    private ulong _dominantBucketKey;

    private ulong _sessionHandle;
    private ulong _traceHandle = ulong.MaxValue;
    private Thread? _traceThread;
    private EventRecordCallback? _callbackPin;
    private bool _disposed;

    public bool IsActive { get; private set; }

    /// <summary>
    /// Monotonic present counter of the dominant active GameLoop render stream (e.g. GLABoxHeadless Vulkan).
    /// Zero CPU/GPU stall; strictly GameLoop render PIDs.
    /// </summary>
    public long TotalPresents
    {
        get
        {
            if (_disposed || !IsActive) return 0;
            lock (_sync)
            {
                if (_dominantBucketKey != 0 && _buckets.TryGetValue(_dominantBucketKey, out var dom))
                    return dom.TotalCount;

                long best = 0;
                foreach (var kv in _buckets)
                {
                    if (kv.Value.TotalCount > best)
                        best = kv.Value.TotalCount;
                }
                return best;
            }
        }
    }

    private EtwPresentFpsMonitor()
    {
        RefreshTargetPids();
        TryStartSession();
    }

    /// <summary>
    /// Returns live GameLoop FPS over the last 1.0 second from the dominant active render stream,
    /// matching GameLoop's own Vulkan/DXGI render FPS accurately without double-counting.
    /// </summary>
    public int? GetCurrentFps()
    {
        if (_disposed || !IsActive) return null;

        long now = Stopwatch.GetTimestamp();
        if (now - _lastPidRefreshTicks > Stopwatch.Frequency)
            RefreshTargetPids();

        long windowStart = now - Stopwatch.Frequency;
        lock (_sync)
        {
            int bestFps = 0;
            ulong bestKey = 0;

            foreach (var kv in _buckets)
            {
                PruneOld(kv.Value.Timestamps, windowStart);
                int fps = kv.Value.Timestamps.Count;
                if (fps > bestFps)
                {
                    bestFps = fps;
                    bestKey = kv.Key;
                }
            }

            if (bestKey != 0)
                _dominantBucketKey = bestKey;

            if (bestFps <= 0) return null;
            return Math.Clamp(bestFps, 1, 999);
        }
    }

    private void RefreshTargetPids()
    {
        _lastPidRefreshTicks = Stopwatch.GetTimestamp();
        var set = new HashSet<uint>();
        foreach (var name in RenderProcessNames)
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (!p.HasExited) set.Add((uint)p.Id);
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
        }
        _targetPids = set;

        // Prune dead PID buckets cleanly
        lock (_sync)
        {
            var deadKeys = new List<ulong>();
            foreach (var k in _buckets.Keys)
            {
                uint pid = (uint)(k >> 1);
                if (!set.Contains(pid)) deadKeys.Add(k);
            }
            foreach (var dk in deadKeys)
            {
                _buckets.Remove(dk);
                if (_dominantBucketKey == dk) _dominantBucketKey = 0;
            }
        }
    }

    private void TryStartSession()
    {
        try
        {
            StopExistingSession();

            int propsSize = Marshal.SizeOf<EventTraceProperties>() + (SessionName.Length + 2) * 2;
            IntPtr propsBuf = Marshal.AllocHGlobal(propsSize);
            try
            {
                ZeroMemory(propsBuf, propsSize);
                var props = new EventTraceProperties
                {
                    Wnode = new WnodeHeader
                    {
                        BufferSize = (uint)propsSize,
                        Flags = WnodeFlagTracedGuid,
                        ClientContext = 1
                    },
                    BufferSize = 64,
                    MinimumBuffers = 2,
                    MaximumBuffers = 16,
                    LogFileMode = EventTraceRealTimeMode,
                    FlushTimer = 1,
                    LoggerNameOffset = (uint)Marshal.SizeOf<EventTraceProperties>()
                };
                Marshal.StructureToPtr(props, propsBuf, false);

                uint startRes = StartTraceW(out _sessionHandle, SessionName, propsBuf);
                if (startRes != 0)
                {
                    _sessionHandle = 0;
                    return;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(propsBuf);
            }

            // Enable DXGI Present events (keyword 0x1) & DxgKrnl Present events (keyword 0x40 = Present)
            Guid dxgi = DxgiProviderGuid;
            _ = EnableTraceEx2(_sessionHandle, ref dxgi, EventControlCodeEnableProvider, TraceLevelInformation, 0x01, 0, 0, IntPtr.Zero);

            Guid dxgk = DxgKrnlProviderGuid;
            _ = EnableTraceEx2(_sessionHandle, ref dxgk, EventControlCodeEnableProvider, TraceLevelInformation, 0x40, 0, 0, IntPtr.Zero);

            _callbackPin = OnEventRecord;
            var logFile = new EventTraceLogfile
            {
                LoggerName = SessionName,
                ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord,
                EventRecordCallback = _callbackPin
            };

            _traceHandle = OpenTraceW(ref logFile);
            if (_traceHandle == ulong.MaxValue)
            {
                StopExistingSession();
                return;
            }

            IsActive = true;
            _traceThread = new Thread(RunTraceLoop)
            {
                IsBackground = true,
                Name = "SimpleEtwFpsTrace",
                Priority = ThreadPriority.BelowNormal
            };
            _traceThread.Start();
        }
        catch
        {
            IsActive = false;
        }
    }

    private void RunTraceLoop()
    {
        try
        {
            var handles = new[] { _traceHandle };
            _ = ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
    }

    private void OnEventRecord(IntPtr recordPtr)
    {
        if (_disposed || recordPtr == IntPtr.Zero) return;

        var header = Marshal.PtrToStructure<EventHeader>(recordPtr);
        if (!_targetPids.Contains(header.ProcessId)) return;

        ushort id = header.EventDescriptor.Id;
        bool isDxgi;
        if (header.ProviderId == DxgiProviderGuid && (id is 42 or 56))
            isDxgi = true;
        else if (header.ProviderId == DxgKrnlProviderGuid && id == 184)
            isDxgi = false;
        else
            return;

        ulong bucketKey = ((ulong)header.ProcessId << 1) | (isDxgi ? 1UL : 0UL);
        long ts = Stopwatch.GetTimestamp();

        lock (_sync)
        {
            if (!_buckets.TryGetValue(bucketKey, out var bucket))
            {
                bucket = new StreamBucket();
                _buckets[bucketKey] = bucket;
            }
            bucket.Timestamps.Enqueue(ts);
            bucket.TotalCount++;

            // Keep dominant bucket locked to whichever stream is presenting fastest
            if (_dominantBucketKey == 0 ||
                (_dominantBucketKey != bucketKey &&
                 (!_buckets.TryGetValue(_dominantBucketKey, out var dom) || bucket.Timestamps.Count > dom.Timestamps.Count)))
            {
                _dominantBucketKey = bucketKey;
            }
        }
    }

    private static void PruneOld(Queue<long> q, long cutoff)
    {
        while (q.Count > 0 && q.Peek() < cutoff)
            q.Dequeue();
    }

    private static void StopExistingSession()
    {
        int propsSize = Marshal.SizeOf<EventTraceProperties>() + (SessionName.Length + 2) * 2;
        IntPtr propsBuf = Marshal.AllocHGlobal(propsSize);
        try
        {
            ZeroMemory(propsBuf, propsSize);
            var props = new EventTraceProperties
            {
                Wnode = new WnodeHeader { BufferSize = (uint)propsSize },
                LoggerNameOffset = (uint)Marshal.SizeOf<EventTraceProperties>()
            };
            Marshal.StructureToPtr(props, propsBuf, false);
            _ = ControlTraceW(0, SessionName, propsBuf, EventTraceControlStop);
        }
        catch { }
        finally
        {
            Marshal.FreeHGlobal(propsBuf);
        }
    }

    private static void ZeroMemory(IntPtr ptr, int size)
    {
        var zeros = new byte[size];
        Marshal.Copy(zeros, 0, ptr, size);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IsActive = false;

        try
        {
            if (_sessionHandle != 0)
            {
                StopExistingSession();
                _sessionHandle = 0;
            }
        }
        catch { }

        try
        {
            if (_traceHandle != ulong.MaxValue)
            {
                _ = CloseTrace(_traceHandle);
                _traceHandle = ulong.MaxValue;
            }
        }
        catch { }
    }

    // ---------- Native ETW P/Invoke ----------

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void EventRecordCallback(IntPtr eventRecord);

    [StructLayout(LayoutKind.Sequential)]
    private struct WnodeHeader
    {
        public uint BufferSize;
        public uint ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceProperties
    {
        public WnodeHeader Wnode;
        public uint BufferSize;
        public uint MinimumBuffers;
        public uint MaximumBuffers;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint FlushTimer;
        public uint EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers;
        public uint FreeBuffers;
        public uint EventsLost;
        public uint BuffersWritten;
        public uint LogBuffersLost;
        public uint RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset;
        public uint LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventDescriptor
    {
        public ushort Id;
        public byte Version;
        public byte Channel;
        public byte Level;
        public byte Opcode;
        public ushort Task;
        public ulong Keyword;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventHeader
    {
        public ushort Size;
        public ushort HeaderType;
        public ushort Flags;
        public ushort EventProperty;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public EventDescriptor EventDescriptor;
        public ulong ProcessorTime;
        public Guid ActivityId;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct EventTraceLogfile
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string? LogFileName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? LoggerName;
        public long CurrentTime;
        public uint BuffersRead;
        public uint ProcessTraceMode;
        public EventTrace CurrentEvent;
        public TraceLogfileHeader LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize;
        public uint Filled;
        public uint EventsLost;
        public EventRecordCallback? EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTrace
    {
        public EventTraceHeader Header;
        public uint InstanceId;
        public uint ParentInstanceId;
        public Guid ParentGuid;
        public IntPtr MofData;
        public uint MofLength;
        public uint ClientContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceHeader
    {
        public ushort Size;
        public ushort FieldTypeFlags;
        public uint Version;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public ulong ProcessorTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceLogfileHeader
    {
        public uint BufferSize;
        public uint Version;
        public uint ProviderVersion;
        public uint NumberOfProcessors;
        public long EndTime;
        public uint TimerResolution;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint BuffersWritten;
        public Guid LogInstanceGuid;
        public IntPtr LoggerName;
        public IntPtr LogFileName;
        public TimeZoneInfoNative TimeZone;
        public long BootTime;
        public long PerfFreq;
        public long StartTime;
        public uint ReservedFlags;
        public uint BuffersLost;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeZoneInfoNative
    {
        public int Bias;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public ushort[] StandardName;
        public SystemTimeNative StandardDate;
        public int StandardBias;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public ushort[] DaylightName;
        public SystemTimeNative DaylightDate;
        public int DaylightBias;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTimeNative
    {
        public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint StartTraceW(out ulong sessionHandle, string sessionName, IntPtr properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ControlTraceW(ulong sessionHandle, string sessionName, IntPtr properties, uint controlCode);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint EnableTraceEx2(
        ulong traceHandle,
        ref Guid providerId,
        uint controlCode,
        byte level,
        ulong matchAnyKeyword,
        ulong matchAllKeyword,
        uint timeout,
        IntPtr enableParameters);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern ulong OpenTraceW(ref EventTraceLogfile logfile);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CloseTrace(ulong traceHandle);
}
