// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Simple;

/// <summary>
/// Zero-ADB, zero-injection live FPS monitor using Windows Event Tracing (ETW) kernel Present events
/// (the exact mechanism used by PresentMon / Intel / AMD overlays).
/// Listens to Microsoft-Windows-DXGI (Event 42) and Microsoft-Windows-DxgKrnl (Event 184) strictly
/// for GameLoop render PIDs, separating DXGI vs DxgKrnl buckets to never double-count frames.
/// </summary>
internal sealed class EtwPresentFpsMonitor : IDisposable
{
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
        "GameLoopEmulator",
        "GameLoopVm",
        "GLABoxHeadless",
        "AndroidEmulatorEx",
        "AndroidEmulatorEn",
        "AndroidEmulator",
        "aow_exe"
    };

    private readonly object _sync = new();
    private readonly Queue<long> _dxgiTimestamps = new(256);
    private readonly Queue<long> _dxgKrnlTimestamps = new(256);
    private long _totalDxgiPresents;
    private long _totalDxgKrnlPresents;
    private volatile HashSet<uint> _targetPids = new();
    private long _lastPidRefreshTicks;

    private ulong _sessionHandle;
    private ulong _traceHandle = ulong.MaxValue;
    private Thread? _traceThread;
    private EventRecordCallback? _callbackPin;
    private bool _disposed;

    public bool IsActive { get; private set; }

    /// <summary>
    /// Monotonic counter of real frames presented by GameLoop (zero CPU/GPU stall, strictly GameLoop PIDs).
    /// </summary>
    public long TotalPresents
    {
        get
        {
            long dxgi = Interlocked.Read(ref _totalDxgiPresents);
            return dxgi > 0 ? dxgi : Interlocked.Read(ref _totalDxgKrnlPresents);
        }
    }

    public EtwPresentFpsMonitor()
    {
        RefreshTargetPids();
        TryStartSession();
    }

    /// <summary>
    /// Returns live GameLoop FPS over the last 1.0 second window, or null if no frames presented recently.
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
            PruneOld(_dxgiTimestamps, windowStart);
            PruneOld(_dxgKrnlTimestamps, windowStart);

            // Prefer DXGI swapchain presents when present (avoids double-counting with DxgKrnl);
            // fall back to DxgKrnl presents for Vulkan / OpenGL GfxStream paths.
            int count = _dxgiTimestamps.Count > 0 ? _dxgiTimestamps.Count : _dxgKrnlTimestamps.Count;
            if (count <= 0) return null;
            return Math.Clamp(count, 1, 999);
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
                        ClientContext = 1 // QPC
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

            // Enable DXGI Present events (keyword 0x1 = default present events) & DxgKrnl Present events (keyword 0x40 = Present)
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
        if (header.ProviderId == DxgiProviderGuid)
        {
            // Event 42 = IDXGISwapChain::Present Start, Event 56 = PresentMPO Start
            if (id is 42 or 56)
            {
                long ts = Stopwatch.GetTimestamp();
                Interlocked.Increment(ref _totalDxgiPresents);
                lock (_sync) _dxgiTimestamps.Enqueue(ts);
            }
        }
        else if (header.ProviderId == DxgKrnlProviderGuid)
        {
            // Event 184 = DxgKrnl Present_Start (covers Vulkan GfxStream & OpenGL!)
            if (id == 184)
            {
                long ts = Stopwatch.GetTimestamp();
                Interlocked.Increment(ref _totalDxgKrnlPresents);
                lock (_sync) _dxgKrnlTimestamps.Enqueue(ts);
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

    [DllImport("advapi32.dll")]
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

    [DllImport("advapi32.dll")]
    private static extern uint ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll")]
    private static extern uint CloseTrace(ulong traceHandle);
}
