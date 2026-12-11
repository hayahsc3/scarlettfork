using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>How starting (or probing) the frame counter's trace went.</summary>
    internal enum FrameTraceOutcome
    {
        /// <summary>Running (for a probe: it could have run; nothing was left behind).</summary>
        Running,
        /// <summary>Windows refused this account (error 5): the one-time setup is what's missing.</summary>
        NoAccess,
        /// <summary>Anything else; the Windows error says what.</summary>
        Failed,
    }

    /// <summary>
    /// The frame counter's own reader of Windows' graphics events, in place of Intel's PresentMon. A tiny real-time ETW
    /// session (<see cref="SessionName"/>) started with a fixed identifier (<see cref="FrameEvents.SessionGuid"/>), with
    /// three providers turned on behind an event ID filter: DXGI's and D3D9's Present start, and DxgKrnl's Present_Info
    /// (<see cref="FrameEvents"/>). Every such event is one frame, counted in <see cref="FrameTally"/>.
    /// Why its own: a session with a fixed identifier falls under the trace rule written for that identifier, which
    /// Windows applies at once; PresentMon's sessions have none and fall under the default rule, which needs
    /// "Performance Log Users" and so a sign-out. The one-time setup (<see cref="FpsSetup.TraceFragment"/>) gives the
    /// player the session's and the providers' rights. Without them <see cref="Start"/> and <see cref="Probe"/> answer
    /// <see cref="FrameTraceOutcome.NoAccess"/>, a normal answer.
    /// Written after <c>Sleep.PowerButtonTrace</c>, with its own declarations so that one is never disturbed. Struct
    /// layouts are the 64-bit ones; on a 32-bit process it refuses.
    /// </summary>
    internal sealed unsafe class FrameTrace : IDisposable
    {
        public const string SessionName = "ScarlettFrames";
        public static readonly Guid SessionGuid = new(FrameEvents.SessionGuid);

        public const int ErrorAccessDenied = 5, ErrorNotSupported = 50, ErrorAlreadyExists = 183, ErrorInstanceNotFound = 4201;

        /// <summary>
        /// How often the session is asked to flush while it runs. Events only reach the reader when a buffer is handed
        /// over, and ETW's own flush timer can't go below a second: without this the counter would lag and jump.
        /// </summary>
        public const int FlushMs = 250;

        private readonly record struct Provider(string Name, Guid Id, ushort EventId, ulong Keyword, bool Required);

        private static readonly Guid DxgiId = new(FrameEvents.DxgiGuid), D3D9Id = new(FrameEvents.D3D9Guid), DxgKrnlId = new(FrameEvents.DxgKrnlGuid);

        /// <summary>DXGI must be on (nearly every game presents through it); one of the other two may fail for a reason other than access.</summary>
        private static readonly Provider[] Providers =
        {
            new("DXGI", DxgiId, FrameEvents.DxgiPresentStart, FrameEvents.DxgiKeyword, true),
            new("D3D9", D3D9Id, FrameEvents.D3D9PresentStart, FrameEvents.D3D9Keyword, false),
            new("DxgKrnl", DxgKrnlId, FrameEvents.DxgKrnlPresentInfo, FrameEvents.DxgKrnlKeyword, false),
        };

        /// <summary>The session stopped delivering on its own (the error of ProcessTrace). On the trace's thread.</summary>
        public event Action<int>? Ended;

        private const uint WnodeFlagTracedGuid = 0x00020000;
        private const uint RealTimeMode = 0x00000100, NoPerProcessorBuffering = 0x10000000, IndependentSessionMode = 0x08000000;
        private const uint ControlStop = 1, ControlFlush = 3;
        private const uint ProcessTraceModeRealTime = 0x00000100, ProcessTraceModeRawTimestamp = 0x00001000, ProcessTraceModeEventRecord = 0x10000000;
        private const uint ClockQpc = 1;
        private const uint EventControlCodeEnableProvider = 1;
        private const uint EventFilterTypeEventId = 0x80000200;
        /// <summary>DXGI_PRESENT_TEST (dxgi.h): a present that tests the output without presenting to it.</summary>
        private const uint DxgiPresentTest = 0x1;
        private const ushort EventHeaderFlag32BitHeader = 0x20;
        private const byte LevelInformation = 4;
        private const ulong InvalidProcessTraceHandle = ulong.MaxValue;
        private const int NameChars = 1024;

        private readonly object _gate = new();
        private readonly object _tallyGate = new();
        private readonly FrameTally _tally = new(System.Diagnostics.Stopwatch.Frequency);
        private ulong _session, _consumer = InvalidProcessTraceHandle;
        private EVENT_TRACE_LOGFILEW* _logfile;
        private char* _loggerName;
        private GCHandle _self;
        private Thread? _thread;
        private Timer? _flushTimer;
        private volatile bool _stopping;
        private bool _started, _flushFailureLogged;

        /// <summary>Whether the session is running and being read.</summary>
        public bool Running { get { lock (_gate) return _started; } }

        // Presents read since the last start, by source (the order of FrameSource). Written on the trace's thread.
        private readonly long[] _read = new long[3];

        /// <summary>
        /// How many presents were read since the last start, as the log says them: which of the three events a game
        /// raises tells its kind (kernel presents alone: Vulkan or OpenGL), and none at all that nothing was heard.
        /// </summary>
        public string ReadSummary =>
            $"{Interlocked.Read(ref _read[(int)FrameSource.Dxgi])} DXGI, {Interlocked.Read(ref _read[(int)FrameSource.D3D9])} D3D9, {Interlocked.Read(ref _read[(int)FrameSource.Kernel])} kernel presents";

        /// <summary>Read the frames under the reader's lock (events keep arriving on the trace's thread).</summary>
        public T Read<T>(Func<FrameTally, T> read)
        {
            lock (_tallyGate) return read(_tally);
        }

        /// <summary>
        /// Start the session, turn the providers on and start reading. A session of this name left by a Scarlett that
        /// died is stopped and the start tried once more. On anything but Running nothing is left behind.
        /// </summary>
        public (FrameTraceOutcome Outcome, int Error) Start()
        {
            lock (_gate)
            {
                if (_started) return (FrameTraceOutcome.Running, 0);
                if (LayoutProblem() is string problem)
                {
                    DebugLogger.Log($"[FPS] trace: not available in this process ({problem})");
                    return (FrameTraceOutcome.Failed, ErrorNotSupported);
                }
                _stopping = false;
                int error = StartSessionOnce();
                if (error != 0) return Outcome(error);

                error = EnableProviders();
                if (error == 0) error = OpenConsumer();
                if (error != 0)
                {
                    StopSessionHandle();
                    FreeConsumer();
                    return Outcome(error);
                }
                lock (_tallyGate) _tally.Clear();
                Array.Clear(_read);
                _started = true;
                _flushFailureLogged = false;
                _thread = new Thread(Consume) { IsBackground = true, Name = "Frame counter trace" };
                _thread.Start();
                _flushTimer = new Timer(_ => Flush(), null, FlushMs, FlushMs);
                return (FrameTraceOutcome.Running, 0);
            }
        }

        /// <summary>
        /// Whether this account may trace right now, observed rather than guessed: start the session, turn the three
        /// providers on, stop it again. A few system calls; nothing is left running. Running when the reader runs.
        /// </summary>
        public (FrameTraceOutcome Outcome, int Error) Probe()
        {
            lock (_gate)
            {
                if (_started) return (FrameTraceOutcome.Running, 0);
                if (LayoutProblem() is string problem)
                {
                    DebugLogger.Log($"[FPS] trace: not available in this process ({problem})");
                    return (FrameTraceOutcome.Failed, ErrorNotSupported);
                }
                int error = StartSessionOnce();
                if (error == 0)
                {
                    error = EnableProviders();
                    StopSessionHandle();
                }
                return Outcome(error);
            }
        }

        /// <summary>Stop the session and wait (bounded) for the reading thread. Safe to call more than once.</summary>
        public void Stop()
        {
            Thread? thread;
            lock (_gate)
            {
                if (!_started) return;
                _stopping = true;
                _flushTimer?.Dispose();
                _flushTimer = null;
                StopSessionHandle();
                thread = _thread;
            }
            if (thread != null && thread != Thread.CurrentThread && !thread.Join(2000))
            {
                // ProcessTrace should have returned when the session stopped; closing the consumer makes it.
                lock (_gate) if (_consumer != InvalidProcessTraceHandle) CloseTrace(_consumer);
                thread.Join(1000);
            }
            lock (_tallyGate) _tally.Clear();
        }

        public void Dispose() => Stop();

        private static (FrameTraceOutcome, int) Outcome(int error) => error switch
        {
            0 => (FrameTraceOutcome.Running, 0),
            ErrorAccessDenied => (FrameTraceOutcome.NoAccess, error),
            _ => (FrameTraceOutcome.Failed, error),
        };

        // ── Session ───────────────────────────────────────────────────────

        /// <summary>Start the session; one left behind (183) is stopped and the start tried once more.</summary>
        private int StartSessionOnce()
        {
            int error = StartSession();
            if (error == ErrorAlreadyExists)
            {
                int stopped = StopSessionByName();
                DebugLogger.Log($"[FPS] trace: a session '{SessionName}' was left behind; stopping it ({stopped}) and starting again");
                error = StartSession();
            }
            return error;
        }

        /// <summary>
        /// The session: QPC time stamps with the session's fixed identifier, small buffers in one shared pool (one
        /// pool keeps the events in order, and a few hundred presents a second fit easily), non-paged memory (the
        /// kernel provider can't write to paged buffers), independent of other sessions.
        /// </summary>
        private int StartSession()
        {
            var buffer = NewProperties(out var props);
            try
            {
                props->Wnode.Guid = SessionGuid;
                props->Wnode.ClientContext = ClockQpc;
                props->BufferSize = 16;
                props->MinimumBuffers = 4;
                props->MaximumBuffers = 32;
                props->LogFileMode = RealTimeMode | NoPerProcessorBuffering | IndependentSessionMode;
                props->FlushTimer = 1;
                ulong handle;
                int error = (int)StartTraceW(&handle, SessionName, props);
                if (error == 0) _session = handle;
                return error;
            }
            finally { NativeMemory.Free(buffer); }
        }

        /// <summary>
        /// Turn the providers on. 0 when DXGI and at least one of the other two are on; 5 as soon as Windows refuses one
        /// (the access is what's missing, whichever it was); otherwise the error that stopped it.
        /// </summary>
        private int EnableProviders()
        {
            int optionalFailed = 0, lastError = 0;
            foreach (var provider in Providers)
            {
                int error = EnableProvider(provider);
                if (error == 0) continue;
                if (error == ErrorAccessDenied) return error;
                DebugLogger.Log($"[FPS] trace: couldn't turn on {provider.Name} ({error})");
                if (provider.Required) return error;
                optionalFailed++;
                lastError = error;
            }
            return optionalFailed > 1 ? lastError : 0;
        }

        private int EnableProvider(Provider provider)
        {
            // EVENT_FILTER_EVENT_ID: BOOLEAN FilterIn, UCHAR Reserved, USHORT Count, USHORT Events[Count].
            byte* filter = stackalloc byte[6];
            filter[0] = 1; // FilterIn: only this ID
            filter[1] = 0;
            *(ushort*)(filter + 2) = 1;
            *(ushort*)(filter + 4) = provider.EventId;
            var descriptor = new EVENT_FILTER_DESCRIPTOR { Ptr = (ulong)filter, Size = 6, Type = EventFilterTypeEventId };
            var parameters = new ENABLE_TRACE_PARAMETERS { Version = 2, EnableFilterDesc = &descriptor, FilterDescCount = 1 };
            var id = provider.Id;
            return (int)EnableTraceEx2(_session, &id, EventControlCodeEnableProvider, LevelInformation, provider.Keyword, provider.Keyword, 0, &parameters);
        }

        private int OpenConsumer()
        {
            _loggerName = (char*)NativeMemory.AllocZeroed((nuint)((SessionName.Length + 1) * sizeof(char)));
            SessionName.AsSpan().CopyTo(new Span<char>(_loggerName, SessionName.Length));
            _logfile = (EVENT_TRACE_LOGFILEW*)NativeMemory.AllocZeroed((nuint)sizeof(EVENT_TRACE_LOGFILEW));
            _self = GCHandle.Alloc(this);
            _logfile->LoggerName = (IntPtr)_loggerName;
            _logfile->ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord | ProcessTraceModeRawTimestamp;
            _logfile->EventRecordCallback = (IntPtr)(delegate* unmanaged<EVENT_RECORD*, void>)&OnEventRecord;
            _logfile->Context = GCHandle.ToIntPtr(_self);
            ulong consumer = OpenTraceW(_logfile);
            if (consumer == InvalidProcessTraceHandle) return Marshal.GetLastPInvokeError() is int e && e != 0 ? e : 1;
            _consumer = consumer;
            return 0;
        }

        private void FreeConsumer()
        {
            if (_self.IsAllocated) _self.Free();
            if (_logfile != null) { NativeMemory.Free(_logfile); _logfile = null; }
            if (_loggerName != null) { NativeMemory.Free(_loggerName); _loggerName = null; }
        }

        private void StopSessionHandle()
        {
            if (_session == 0) return;
            var buffer = NewProperties(out var props);
            try
            {
                int result = (int)ControlTraceW(_session, null, props, ControlStop);
                if (result != 0 && result != ErrorInstanceNotFound) DebugLogger.Log($"[FPS] trace: stopping the session failed ({result})");
            }
            finally { NativeMemory.Free(buffer); }
            _session = 0;
        }

        private static int StopSessionByName()
        {
            var buffer = NewProperties(out var props);
            try { return (int)ControlTraceW(0, SessionName, props, ControlStop); }
            finally { NativeMemory.Free(buffer); }
        }

        /// <summary>Hand the filled buffers over now (see <see cref="FlushMs"/>), and forget frames too old to matter.</summary>
        private void Flush()
        {
            lock (_gate)
            {
                if (!_started || _stopping || _session == 0) return;
                var buffer = NewProperties(out var props);
                try
                {
                    int result = (int)ControlTraceW(_session, null, props, ControlFlush);
                    if (result != 0 && !_flushFailureLogged)
                    {
                        _flushFailureLogged = true;
                        DebugLogger.Log($"[FPS] trace: flushing failed ({result}); frames arrive within ETW's own second instead");
                    }
                }
                finally { NativeMemory.Free(buffer); }
            }
            lock (_tallyGate) _tally.Prune(System.Diagnostics.Stopwatch.GetTimestamp());
        }

        /// <summary>EVENT_TRACE_PROPERTIES followed by room for the session and log file names, zeroed. Free with NativeMemory.Free.</summary>
        private static void* NewProperties(out EVENT_TRACE_PROPERTIES* props)
        {
            int size = sizeof(EVENT_TRACE_PROPERTIES) + 2 * NameChars * sizeof(char);
            void* buffer = NativeMemory.AllocZeroed((nuint)size);
            props = (EVENT_TRACE_PROPERTIES*)buffer;
            props->Wnode.BufferSize = (uint)size;
            props->Wnode.Flags = WnodeFlagTracedGuid;
            props->LoggerNameOffset = (uint)sizeof(EVENT_TRACE_PROPERTIES);
            props->LogFileNameOffset = (uint)(sizeof(EVENT_TRACE_PROPERTIES) + NameChars * sizeof(char));
            return buffer;
        }

        // ── Reading ───────────────────────────────────────────────────────

        private void Consume()
        {
            int result;
            ulong consumer = _consumer;
            try { result = (int)ProcessTrace(&consumer, 1, null, null); }
            catch (Exception ex) { DebugLogger.Log($"[FPS] trace: ProcessTrace threw {ex.Message}"); result = -1; }
            bool expected;
            lock (_gate)
            {
                expected = _stopping;
                if (_consumer != InvalidProcessTraceHandle) CloseTrace(_consumer);
                _consumer = InvalidProcessTraceHandle;
                _flushTimer?.Dispose();
                _flushTimer = null;
                // Ended on its own (stopped from outside, or failed): don't leave the session behind.
                if (!expected) StopSessionHandle();
                FreeConsumer();
                _started = false;
            }
            if (expected) return;
            DebugLogger.Log($"[FPS] trace: the session ended on its own ({result})");
            try { Ended?.Invoke(result); }
            catch (Exception ex) { DebugLogger.Log($"[FPS] trace: end handler failed: {ex.Message}"); }
        }

        [UnmanagedCallersOnly]
        private static void OnEventRecord(EVENT_RECORD* record)
        {
            try
            {
                if (record == null || record->UserContext == IntPtr.Zero) return;
                if (GCHandle.FromIntPtr(record->UserContext).Target is FrameTrace trace) trace.OnEvent(record);
            }
            catch { /* nothing may escape into ETW */ }
        }

        /// <summary>
        /// One present: DXGI and D3D9 by swap chain (the event's first field, a pointer of the presenting process's
        /// size), the kernel's as one stream per process. Anything else (the session's own header event) is skipped,
        /// and so is a DXGI TEST present — see below.
        /// </summary>
        private void OnEvent(EVENT_RECORD* record)
        {
            ref var header = ref record->EventHeader;
            ushort id = header.EventDescriptor.Id;
            FrameSource source;
            if (header.ProviderId == DxgiId) { if (id != FrameEvents.DxgiPresentStart) return; source = FrameSource.Dxgi; }
            else if (header.ProviderId == DxgKrnlId) { if (id != FrameEvents.DxgKrnlPresentInfo) return; source = FrameSource.Kernel; }
            else if (header.ProviderId == D3D9Id) { if (id != FrameEvents.D3D9PresentStart) return; source = FrameSource.D3D9; }
            else return;

            ulong chain = 0;
            if (source != FrameSource.Kernel && record->UserData != IntPtr.Zero)
            {
                bool narrow = (header.Flags & EventHeaderFlag32BitHeader) != 0;
                if (narrow && record->UserDataLength >= 4) chain = Unsafe.ReadUnaligned<uint>((void*)record->UserData);
                else if (!narrow && record->UserDataLength >= 8) chain = Unsafe.ReadUnaligned<ulong>((void*)record->UserData);
                // The present's flags follow the swap chain's pointer. A TEST present (DXGI_PRESENT_TEST) only asks
                // whether the output would take the frame — what a game calls to check for full screen — and puts
                // nothing on screen, so it is not a frame: dropped as PresentMon drops it. Without this a game
                // polling every frame counts twice: once for its test, once for its present.
                if (source == FrameSource.Dxgi)
                {
                    int flagsAt = narrow ? 4 : 8;
                    if (record->UserDataLength >= flagsAt + sizeof(uint)
                        && (Unsafe.ReadUnaligned<uint>((byte*)record->UserData + flagsAt) & DxgiPresentTest) != 0) return;
                }
            }
            int pid = (int)header.ProcessId;
            long at = header.TimeStamp;
            Interlocked.Increment(ref _read[(int)source]);
            lock (_tallyGate) _tally.Add(pid, source, chain, at);
        }

        /// <summary>Null when the structs below match the 64-bit Windows layouts this class was written against.</summary>
        internal static string? LayoutProblem()
        {
            if (IntPtr.Size != 8) return "32-bit process";
            if (sizeof(EVENT_TRACE_PROPERTIES) != 120) return $"EVENT_TRACE_PROPERTIES is {sizeof(EVENT_TRACE_PROPERTIES)} bytes";
            if (sizeof(EVENT_TRACE_LOGFILEW) != 448) return $"EVENT_TRACE_LOGFILEW is {sizeof(EVENT_TRACE_LOGFILEW)} bytes";
            if (sizeof(EVENT_RECORD) != 112) return $"EVENT_RECORD is {sizeof(EVENT_RECORD)} bytes";
            if (sizeof(ENABLE_TRACE_PARAMETERS) != 48) return $"ENABLE_TRACE_PARAMETERS is {sizeof(ENABLE_TRACE_PARAMETERS)} bytes";
            if (Marshal.OffsetOf<EVENT_TRACE_LOGFILEW>(nameof(EVENT_TRACE_LOGFILEW.Context)) != 440) return "EVENT_TRACE_LOGFILEW.Context misplaced";
            if (Marshal.OffsetOf<EVENT_RECORD>(nameof(EVENT_RECORD.UserContext)) != 104) return "EVENT_RECORD.UserContext misplaced";
            return null;
        }

        // ── Win32 (evntrace.h, evntcons.h, evntprov.h; 64-bit layouts) ──

        [StructLayout(LayoutKind.Sequential)]
        private struct WNODE_HEADER
        {
            public uint BufferSize, ProviderId;
            public ulong HistoricalContext;
            public long TimeStamp; // union with KernelHandle
            public Guid Guid;
            public uint ClientContext, Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_TRACE_PROPERTIES
        {
            public WNODE_HEADER Wnode;
            public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
            public int AgeLimit;
            public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
            public IntPtr LoggerThreadId;
            public uint LogFileNameOffset, LoggerNameOffset;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_FILTER_DESCRIPTOR
        {
            public ulong Ptr;
            public uint Size, Type;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ENABLE_TRACE_PARAMETERS
        {
            public uint Version, EnableProperty, ControlFlags;
            public Guid SourceId;
            public EVENT_FILTER_DESCRIPTOR* EnableFilterDesc;
            public uint FilterDescCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_TRACE_HEADER
        {
            public ushort Size, FieldTypeFlags;
            public uint Version, ThreadId, ProcessId;
            public long TimeStamp;
            public Guid Guid;
            public ulong ProcessorTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_TRACE
        {
            public EVENT_TRACE_HEADER Header;
            public uint InstanceId, ParentInstanceId;
            public Guid ParentGuid;
            public IntPtr MofData;
            public uint MofLength, ClientContext;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TRACE_LOGFILE_HEADER
        {
            public uint BufferSize, Version, ProviderVersion, NumberOfProcessors;
            public long EndTime;
            public uint TimerResolution, MaximumFileSize, LogFileMode, BuffersWritten;
            public Guid LogInstanceGuid;
            public IntPtr LoggerName, LogFileName;
            public fixed byte TimeZone[172]; // TIME_ZONE_INFORMATION
            public long BootTime, PerfFreq, StartTime;
            public uint ReservedFlags, BuffersLost;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_TRACE_LOGFILEW
        {
            public IntPtr LogFileName, LoggerName;
            public long CurrentTime;
            public uint BuffersRead, ProcessTraceMode;
            public EVENT_TRACE CurrentEvent;
            public TRACE_LOGFILE_HEADER LogfileHeader;
            public IntPtr BufferCallback;
            public uint BufferSize, Filled, EventsLost;
            public IntPtr EventRecordCallback;
            public uint IsKernelTrace;
            public IntPtr Context;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_DESCRIPTOR
        {
            public ushort Id;
            public byte Version, Channel, Level, Opcode;
            public ushort Task;
            public ulong Keyword;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_HEADER
        {
            public ushort Size, HeaderType, Flags, EventProperty;
            public uint ThreadId, ProcessId;
            public long TimeStamp;
            public Guid ProviderId;
            public EVENT_DESCRIPTOR EventDescriptor;
            public ulong ProcessorTime;
            public Guid ActivityId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_RECORD
        {
            public EVENT_HEADER EventHeader;
            public byte ProcessorNumber, Alignment;
            public ushort LoggerId;
            public ushort ExtendedDataCount, UserDataLength;
            public IntPtr ExtendedData, UserData, UserContext;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint StartTraceW(ulong* handle, string name, EVENT_TRACE_PROPERTIES* properties);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint ControlTraceW(ulong handle, string? name, EVENT_TRACE_PROPERTIES* properties, uint code);
        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern uint EnableTraceEx2(ulong handle, Guid* provider, uint code, byte level, ulong matchAny, ulong matchAll, uint timeout, ENABLE_TRACE_PARAMETERS* parameters);
        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern ulong OpenTraceW(EVENT_TRACE_LOGFILEW* logfile);
        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern uint ProcessTrace(ulong* handles, uint count, long* start, long* end);
        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern uint CloseTrace(ulong handle);
    }
}
