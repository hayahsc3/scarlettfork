using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// AMD driver graphics features through ADLX (amdadlx64.dll, installed with the Radeon driver):
    /// Radeon Super Resolution (RSR: the driver's FSR 1 upscaler, for any full-screen game), the FSR upscaling upgrade
    /// (shown as "FSR 4.1": games made with FSR 3.1 or newer get the driver's FSR 4 upscaler instead), AMD Fluid Motion
    /// Frames (driver frame generation), Radeon Image Sharpening and Frame Rate Target Control (the driver's frame rate
    /// limit). Calls go straight through the ADLX C vtables (layout from the ADLX SDK headers). Everything is
    /// optional: on other GPUs, or older drivers, the features report as unsupported.
    /// </summary>
    public static unsafe class AmdGraphics
    {
        /// <param name="Waiting">The driver can't say whether it has the feature until AMD Software's service runs (RSR on the
        /// Legion Go 2). Not supported yet: shown, and a press starts AMD Software.</param>
        /// <param name="Pending">While <paramref name="Waiting"/>: it was asked to be on, and will be tried then.</param>
        public sealed record Feature(bool Supported, bool On, int Sharpness = 0, int Min = 0, int Max = 0, bool Waiting = false, bool Pending = false)
        {
            /// <summary>On, or about to be: what a press turns around.</summary>
            public bool Wanted => On || Pending;
        }

        internal const string RsrName = "RSR", Fsr4Name = "FSR 4.1", FrameGenName = "frame generation", LimitName = "a frame rate limit";
        public sealed record FrameRate(bool Supported, bool On, int Fps = 0, int Min = 0, int Max = 0);
        public sealed record Snapshot(Feature Rsr, Feature Fsr4, Feature FrameGen, Feature Sharpening, FrameRate FrameLimit);

        private static readonly Feature None = new(false, false);
        private static readonly FrameRate NoLimit = new(false, false);
        private static readonly object Gate = new();
        private static IntPtr _system;
        private static bool _tried;
        private static Snapshot? _cached;
        private static DateTime _cachedAt;
        private static int _frameLimitSeen;

        /// <summary>
        /// The frame rate limit as last read from or written to the driver (0: off), without asking the driver again:
        /// for a check that runs often (FrameLimitCheck). 0 until something read it this run (a game change or a change
        /// in Scarlett writes it, the menu reads it).
        /// </summary>
        public static int FrameLimitSeen => System.Threading.Volatile.Read(ref _frameLimitSeen);

        [StructLayout(LayoutKind.Sequential)] private struct IntRange { public int Min, Max, Step; }

        // ADLX_SUCCEEDED: OK, ALREADY_ENABLED, ALREADY_INITIALIZED
        private static bool Ok(int r) => r is 0 or 1 or 2;
        private static void** Vtbl(IntPtr obj) => *(void***)obj;
        private static void Release(IntPtr obj) { if (obj != IntPtr.Zero) ((delegate* unmanaged<IntPtr, int>)Vtbl(obj)[1])(obj); }

        /// <summary>Current state, at most 5 seconds old (the widget asks every second).</summary>
        public static Snapshot Read()
        {
            lock (Gate)
            {
                if (_cached != null && DateTime.UtcNow - _cachedAt < TimeSpan.FromSeconds(5)) return _cached;
                _cached = new Snapshot(Rsr(null, null), Fsr4(null), FrameGen(null), Sharpening(null, null), FrameRateTarget(null, null));
                _cachedAt = DateTime.UtcNow;
                return _shown = _cached;
            }
        }

        // The last state read, for Shown: kept through changes (a change clears _cached only).
        private static volatile Snapshot? _shown;
        private static readonly Snapshot Unknown = new(None, None, None, None, NoLimit);

        /// <summary>
        /// The state to show on the UI thread (menu tiles and rows): <see cref="Read"/>, except while another thread holds
        /// the driver for a change (a game preset written on its worker, a frame rate limit), when it is the last state
        /// read rather than a wait on that change. Its end is shown by what follows it (GamePresets.Changed,
        /// <see cref="Changed"/>). Not for deciding a change: that reads with <see cref="Read"/>.
        /// </summary>
        public static Snapshot Shown()
        {
            if (!System.Threading.Monitor.TryEnter(Gate)) return _shown ?? Unknown;
            try { return Read(); }
            finally { System.Threading.Monitor.Exit(Gate); }
        }

        /// <summary>
        /// The last state read (by <see cref="Read"/> or <see cref="Shown"/>, on any thread), however old, without asking
        /// the driver or waiting on it; with nothing read yet this run, every feature unsupported. For what is drawn again
        /// on every press and must never wait on ADLX (the game page's Performance strip, the Game preset editor as it
        /// opens): the background read of the summaries (GamePresets.SeenForSummary, again every 10 s while they are
        /// drawn) keeps it fresh and says when its first read is in (GamePresets.Changed). Not for deciding a change:
        /// that reads with <see cref="Read"/>.
        /// </summary>
        public static Snapshot LastShown => _shown ?? Unknown;

        /// <param name="background">Asked by a game's preset, not by a press: AMD Software isn't started for it while a game loads.</param>
        public static string? SetRsr(bool? on, int? sharpness, bool background = false)
        {
            lock (Gate)
            {
                // Its sharpness has no range while RSR waits to be turned on or off, and mustn't take that change's place.
                if (on == null && Waiting.ContainsKey(RsrName)) return null;
                return Change(() => Rsr(on, sharpness) is var f && (f.Supported || f.Waiting), RsrName, background, wanted: new(on, sharpness));
            }
        }
        /// <inheritdoc cref="SetRsr"/>
        public static string? SetFsr4(bool on, bool background = false) => Change(() => Fsr4(on).Supported, Fsr4Name, background, wanted: new(on, null));
        /// <inheritdoc cref="SetRsr"/>
        public static string? SetFrameGen(bool on, bool background = false) => Change(() => FrameGen(on).Supported, FrameGenName, background, wanted: new(on, null));
        public static string? SetSharpening(bool? on, int? sharpness) => Change(() => Sharpening(on, sharpness).Supported, "image sharpening");
        /// <summary>Off (on = false) keeps the driver's last value for the next time it's turned on.</summary>
        /// <remarks>
        /// A refused write isn't reported: the limit is applied on its own at every game switch (FrameLimit), not only when
        /// asked. It is tried again like any other change; FrameLimit drops it once another limit applies.
        /// </remarks>
        public static string? SetFrameLimit(bool? on, int? fps) => Change(() => FrameRateTarget(on, fps).Supported, LimitName, background: true, reportRefused: false);

        /// <summary>
        /// Set while a change is applied when the driver turns a write down (ADLX_FAIL and the like): the feature reports
        /// as supported but the driver won't change it. Seen 2026-12-11 on the Legion Go 2 (driver 32.0.23033.5002): AFMF
        /// reads supported and off, SetEnabled(true) answers ADLX_FAIL from any process, nothing that conflicts is on.
        /// </summary>
        private static bool _refused;

        /// <summary>AMD Software is being started for changes the driver turned down (<see cref="RetryLater"/>).</summary>
        public static event Action<string>? AmdSoftwareStarting;

        /// <summary>A change retried once AMD Software was started: its name, and the error if it still didn't take.</summary>
        public static event Action<string, string?>? Retried;

        /// <summary>The driver's values may have changed outside a Set call (a retry): menus showing them read again.</summary>
        public static event Action? Changed;

        /// <summary>What a change asked for: on or off, and the sharpness with it.</summary>
        internal readonly record struct Asked(bool? On, int? Sharpness);
        private sealed record Pending(Func<bool> Apply, bool Report, bool Background, Asked Wanted);

        // Changes the driver turned down that are tried again, by name: the newest of each.
        private static readonly System.Collections.Generic.Dictionary<string, Pending> Waiting = new();
        private static bool _working;
        private static volatile bool _screenOff;
        // The service runs and the driver still couldn't say whether it has RSR: shown as unsupported until the next wake.
        private static bool _rsrGaveUp;
        // RSR couldn't be read, and how the driver had it when it first could be (RsrFound).
        private static bool _rsrUnread;
        private static volatile Feature? _rsrFound;
        private static DateTime _limitGaveUpAt = DateTime.MinValue;
        private static DateTime _startFailedAt = DateTime.MinValue, _startedAheadAt = DateTime.MinValue;
        private static readonly TimeSpan StartBackoff = TimeSpan.FromMinutes(10);

        /// <summary>A change turned down is waiting to be tried again.</summary>
        internal static bool ChangeWaiting { get { lock (Gate) return Waiting.Count > 0; } }

        /// <summary>The change of this name was turned down and will be tried again: the driver doesn't have it yet.</summary>
        internal static bool IsPending(string name) { lock (Gate) return Waiting.ContainsKey(name); }

        /// <summary>The frame rate limit that applies is the one the driver has: an earlier one still waiting is dropped.</summary>
        internal static void DropFrameLimit() { lock (Gate) Waiting.Remove(LimitName); }

        /// <summary>
        /// How the driver had RSR when it could first be read after a time it couldn't, before Scarlett changed it; null
        /// when it was readable all along, or still isn't.
        /// </summary>
        internal static Feature? RsrFound => _rsrFound;

        private static string? Change(Func<bool> apply, string name, bool background = false, bool reportRefused = true, Asked wanted = default)
        {
            lock (Gate)
            {
                _refused = false;
                bool supported = apply();
                _cached = null;
                if (supported && _refused && RetryLater(new Pending(apply, reportRefused, background, wanted), name)) return null;
                Waiting.Remove(name); // an older change still waiting must not come after this one
                if (!supported) return $"This device's graphics driver doesn't support {name}";
                return _refused && reportRefused ? Refused(name) : null;
            }
        }

        private static string Refused(string name) => $"The graphics driver didn't change {name}. Try it in AMD Software.";

        /// <summary>
        /// Under <see cref="Gate"/>. Some drivers only take a change through AMD Software's service (the Legion Go 2's):
        /// it is started without a window and the change tried again in the background; <see cref="Retried"/> says how it
        /// went. True when it will be tried again.
        /// </summary>
        private static bool RetryLater(Pending change, string name)
        {
            if (_working) { Waiting[name] = change; return true; }
            bool store = AmdSoftware.StoreInstall;
            if (store && _screenOff)
            {
                DebugLogger.Log($"[AMD] {name} turned down with the screen off: again when it is on");
                Waiting[name] = change;
                return true;
            }
            if (AmdSoftware.ServiceRunning)
            {
                DebugLogger.Log($"[AMD] {name} turned down with AMD Software's service running");
                // The desktop install's service answers at once: no for good.
                if (!store) return false;
                // The frame rate limit is written again at every change of game or power: not a round of tries each time.
                if (!change.Report && DateTime.UtcNow - _limitGaveUpAt < StartBackoff) return false;
                Waiting[name] = change;
                Work(start: false);
                return true;
            }
            if (DateTime.UtcNow - _startFailedAt < StartBackoff) return false; // it didn't start a moment ago: not again yet
            if (AmdSoftware.Installed(out _) == AmdSoftware.Install.None)
            {
                DebugLogger.Log($"[AMD] {name} turned down; AMD Software isn't installed to start");
                return false;
            }
            if (store && change.Background)
            {
                // Its service was started a moment ago and has ended again: not over and over.
                if (DateTime.UtcNow - _startedAheadAt < StartBackoff)
                {
                    DebugLogger.Log($"[AMD] {name} turned down; AMD Software's service was started already and doesn't run any more");
                    return false;
                }
                if (AmdSoftwareStart.Ask())
                {
                    DebugLogger.Log($"[AMD] {name} turned down without AMD Software's service: starting it once no game is loading");
                    Waiting[name] = change;
                    return true;
                }
            }
            DebugLogger.Log($"[AMD] {name} turned down without AMD Software's service: starting it");
            Waiting[name] = change;
            Work(start: true);
            if (change.Report) AmdSoftwareStarting?.Invoke(name);
            return true;
        }

        /// <summary>
        /// A game's preset is about to be written, or the normal settings put back: what was asked for before it, by a
        /// preset or in the menu of the game that ended, no longer applies. Only what a preset holds; the frame rate limit
        /// is FrameLimit's. Returns what was dropped, by name: what the driver was meant to have instead of what it has.
        /// </summary>
        internal static System.Collections.Generic.IReadOnlyDictionary<string, Asked> DropPresetChanges()
        {
            var dropped = new System.Collections.Generic.Dictionary<string, Asked>();
            lock (Gate)
                foreach (string name in new[] { RsrName, Fsr4Name, FrameGenName })
                    if (Waiting.Remove(name, out var change))
                    {
                        dropped[name] = change.Wanted;
                        DebugLogger.Log($"[AMD] {name}: no longer waiting, other settings are being written");
                    }
            return dropped;
        }

        /// <summary>The screen went off or came on: the driver turns changes down while it is off, so those wait for it.</summary>
        internal static void OnDisplay(bool on)
        {
            // Told on the thread that hears of the screen: it doesn't wait on the driver.
            _screenOff = !on;
            if (!on) return;
            System.Threading.Tasks.Task.Run(() =>
            {
                lock (Gate)
                {
                    _rsrGaveUp = false;
                    _startFailedAt = _startedAheadAt = _limitGaveUpAt = DateTime.MinValue;
                    if (Waiting.Count > 0 && !_working && !_screenOff && AmdSoftware.ServiceRunning) Work(start: false);
                }
            });
        }

        /// <summary>Starts AMD Software when a change waits for it, or the driver can't say whether it has RSR without it.</summary>
        internal static void StartIfNeeded()
        {
            lock (Gate)
            {
                if (_working || _screenOff) return;
                _cached = null;
                if (Waiting.Count == 0 && !Read().Rsr.Waiting) return;
                bool running = AmdSoftware.ServiceRunning;
                if (!running)
                {
                    if (DateTime.UtcNow - _startFailedAt < StartBackoff || DateTime.UtcNow - _startedAheadAt < StartBackoff) return;
                    _startedAheadAt = DateTime.UtcNow;
                }
                DebugLogger.Log(running ? "[AMD] RSR can't be read with AMD Software's service running: trying again"
                    : "[AMD] starting AMD Software ahead (" + (Waiting.Count > 0 ? string.Join(", ", Waiting.Keys) : "RSR can't be read without its service") + ")");
                Work(start: !running);
            }
        }

        /// <summary>
        /// Under <see cref="Gate"/>. In the background: AMD Software started (<paramref name="start"/>), then every waiting
        /// change tried again: once at once after a start, and with the Store version again after each of
        /// <see cref="AmdSoftwareRules.Retries"/>, each time over a fresh ADLX session (one opened before the service ran
        /// may not know it). Ends early when the screen goes off; <see cref="OnDisplay"/> goes on then.
        /// </summary>
        private static void Work(bool start)
        {
            _working = true;
            System.Threading.Tasks.Task.Run(() =>
            {
                var results = new System.Collections.Generic.List<(string Name, string? Error)>();
                bool up = true, leftForScreen = false, again = false;
                try
                {
                    if (start) up = AmdSoftware.StartQuietly();
                    if (up && start) TryWaiting(results, reopen: false);
                    if (up && AmdSoftware.StoreInstall)
                        foreach (var wait in AmdSoftwareRules.Retries)
                        {
                            lock (Gate)
                            {
                                leftForScreen = _screenOff;
                                if (leftForScreen || !Unanswered()) break;
                            }
                            System.Threading.Thread.Sleep(wait);
                            TryWaiting(results, reopen: true);
                        }
                }
                catch (Exception ex) { DebugLogger.Log($"[AMD] AMD Software: {ex.Message}"); }
                lock (Gate)
                {
                    if (!up) _startFailedAt = DateTime.UtcNow;
                    // Left early for the screen, which is on again by now: once more, with the tries it is due.
                    if (up && leftForScreen && !_screenOff && Unanswered()) again = true;
                    else if (!up || !_screenOff)
                    {
                        foreach (var (name, change) in Waiting)
                        {
                            if (up) DebugLogger.Log($"[AMD] {name} still turned down with AMD Software running");
                            if (change.Report) results.Add((name, Refused(name)));
                            else _limitGaveUpAt = DateTime.UtcNow;
                        }
                        Waiting.Clear();
                        if (up && Rsr(null, null).Waiting)
                        {
                            _rsrGaveUp = true;
                            DebugLogger.Log("[AMD] RSR still can't be read with AMD Software running");
                        }
                    }
                    _working = false;
                    _cached = null;
                    if (again) Work(start: false);
                }
                foreach (var (what, error) in results) Retried?.Invoke(what, error);
                Changed?.Invoke();
            });
        }

        /// <summary>Under <see cref="Gate"/>: a change waits, or RSR can't be read yet.</summary>
        private static bool Unanswered() => Waiting.Count > 0 || Rsr(null, null).Waiting;

        private static void TryWaiting(System.Collections.Generic.List<(string Name, string? Error)> results, bool reopen)
        {
            lock (Gate)
            {
                if (_screenOff) return;
                if (reopen && !Reopen()) return; // nothing to ask: the changes wait for the next try
                foreach (var (name, change) in System.Linq.Enumerable.ToArray(Waiting))
                {
                    _refused = false;
                    bool supported = change.Apply();
                    if (supported && _refused) continue;
                    Waiting.Remove(name);
                    DebugLogger.Log($"[AMD] {name} again with AMD Software running: {(supported ? "taken" : "not supported")}");
                    // A preset's own change is said only when it fails; its start wasn't announced either (RetryLater).
                    if (supported && change.Background && AmdSoftware.StoreInstall) continue;
                    if (change.Report) results.Add((name, supported ? null : $"This device's graphics driver doesn't support {name}"));
                }
                _cached = null;
            }
        }

        // ── ADLX ────────────────────────────────────────────────────────

        // A session that was open and couldn't be opened again (just after a wake, as the service comes up) is tried once
        // more by the reads that follow, a second apart. One that never opened isn't: the driver has no ADLX.
        private static DateTime? _openAgainAt;
        private static readonly TimeSpan OpenAgain = TimeSpan.FromSeconds(1);

        private static bool Init()
        {
            if (_system != IntPtr.Zero) return true;
            // A safe start (SafeStart): ADLX isn't loaded, so every feature reads as unsupported this run.
            if (SafeStart.Active || (_tried && (_openAgainAt is not { } at || DateTime.UtcNow < at))) return false;
            _tried = true;
            if (Open())
            {
                _openAgainAt = null;
                return true;
            }
            if (_openAgainAt != null) _openAgainAt = DateTime.UtcNow + OpenAgain;
            return false;
        }

        /// <summary>
        /// Under <see cref="Gate"/>: a new ADLX session. Nothing holds an object of the old one, every call here gets and
        /// releases its own. False when there is none now.
        /// </summary>
        private static bool Reopen()
        {
            if (_system == IntPtr.Zero) return Init();
            if (!NativeLibrary.TryLoad("amdadlx64.dll", typeof(AmdGraphics).Assembly, DllImportSearchPath.System32, out var module)
                || !NativeLibrary.TryGetExport(module, "ADLXTerminate", out var terminate)) return true;
            _system = IntPtr.Zero;
            int r = ((delegate* unmanaged<int>)terminate)();
            if (!Ok(r)) DebugLogger.Log($"[AMD] ADLX end failed ({r})");
            if (Open()) return true;
            _openAgainAt = DateTime.UtcNow + OpenAgain;
            return false;
        }

        private static bool Open()
        {
            try
            {
                if (!NativeLibrary.TryLoad("amdadlx64.dll", typeof(AmdGraphics).Assembly, DllImportSearchPath.System32, out var module))
                {
                    DebugLogger.Log("[AMD] ADLX not installed");
                    return false;
                }
                var query = (delegate* unmanaged<ulong*, int>)NativeLibrary.GetExport(module, "ADLXQueryFullVersion");
                var init = (delegate* unmanaged<ulong, IntPtr*, int>)NativeLibrary.GetExport(module, "ADLXInitialize");
                ulong version;
                int r = query(&version);
                if (!Ok(r)) { DebugLogger.Log($"[AMD] ADLX version query failed ({r})"); return false; }
                IntPtr system;
                r = init(version, &system); // the driver's own version, so older drivers accept it
                if (!Ok(r) || system == IntPtr.Zero) { DebugLogger.Log($"[AMD] ADLX init failed ({r})"); return false; }
                _system = system;
                DebugLogger.Log($"[AMD] ADLX {version >> 48}.{(version >> 32) & 0xFFFF}.{(version >> 16) & 0xFFFF} ready");
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[AMD] ADLX unavailable: {ex.Message}");
                return false;
            }
        }

        /// <summary>IADLXSystem::Get3DSettingsServices (vtable slot 7). Release the result.</summary>
        private static IntPtr Services()
        {
            if (!Init()) return IntPtr.Zero;
            IntPtr svc;
            return Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(_system)[7])(_system, &svc)) ? svc : IntPtr.Zero;
        }

        /// <summary>Radeon Super Resolution: services slot 14; IsSupported 3, IsEnabled 4, SetEnabled 5, range 6, get 7, set 8.</summary>
        private static Feature Rsr(bool? on, int? sharpness)
        {
            IntPtr svc = Services(), rsr = IntPtr.Zero;
            try
            {
                if (svc == IntPtr.Zero || !Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(svc)[14])(svc, &rsr)) || rsr == IntPtr.Zero) return None;
                var v = Vtbl(rsr);
                byte supported = 0, enabled = 0;
                int answer = ((delegate* unmanaged<IntPtr, byte*, int>)v[3])(rsr, &supported);
                if (supported == 0)
                {
                    // An error isn't a no: the Legion Go 2's driver answers ADLX_FAIL (3) here until AMD Software's service runs.
                    if (Ok(answer) || _rsrGaveUp || !AmdSoftware.StoreInstall) return None;
                    if (on != null || sharpness != null) _refused = true;
                    _rsrUnread = true;
                    _rsrFound = null;
                    return new Feature(false, false, Waiting: true, Pending: Waiting.TryGetValue(RsrName, out var asked) && asked.Wanted.On == true);
                }
                if (_rsrUnread)
                {
                    byte was = 0;
                    int with = 0;
                    ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(rsr, &was);
                    ((delegate* unmanaged<IntPtr, int*, int>)v[7])(rsr, &with);
                    _rsrFound = new Feature(true, was != 0, with);
                    _rsrUnread = false;
                }
                if (on is bool o) Log("RSR", ((delegate* unmanaged<IntPtr, byte, int>)v[5])(rsr, (byte)(o ? 1 : 0)));
                IntRange range;
                ((delegate* unmanaged<IntPtr, IntRange*, int>)v[6])(rsr, &range);
                if (sharpness is int s) Log("RSR sharpness", ((delegate* unmanaged<IntPtr, int, int>)v[8])(rsr, Math.Clamp(s, range.Min, range.Max)));
                int sharp = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(rsr, &enabled);
                ((delegate* unmanaged<IntPtr, int*, int>)v[7])(rsr, &sharp);
                return new Feature(true, enabled != 0, sharp, range.Min, range.Max);
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] RSR: {ex.Message}"); return None; }
            finally { Release(rsr); Release(svc); }
        }

        /// <summary>
        /// The FSR upscaling upgrade on the first GPU (ADLX 1.5, drivers with FSR 4): IADLX3DSettingsServices3
        /// GetFidelityFXSuperResolution (slot 19); IsSupported 3, IsEnabled 4, SetEnabled 5. The driver applies it only in
        /// games made with FSR 3.1 or newer, where the game's own FSR setting is on.
        /// </summary>
        private static Feature Fsr4(bool? on)
        {
            IntPtr svc = Services(), svc3 = IntPtr.Zero, list = IntPtr.Zero, gpu = IntPtr.Zero, fsr = IntPtr.Zero;
            try
            {
                if (svc == IntPtr.Zero) return None;
                // Older drivers don't have the third services interface: FSR 4.1 is then unsupported.
                fixed (char* iid = "IADLX3DSettingsServices3")
                    if (!Ok(((delegate* unmanaged<IntPtr, char*, IntPtr*, int>)Vtbl(svc)[2])(svc, iid, &svc3)) || svc3 == IntPtr.Zero) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(_system)[1])(_system, &list)) || list == IntPtr.Zero) return None;
                if (((delegate* unmanaged<IntPtr, uint>)Vtbl(list)[3])(list) == 0) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Vtbl(list)[11])(list, 0, &gpu)) || gpu == IntPtr.Zero) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Vtbl(svc3)[19])(svc3, gpu, &fsr)) || fsr == IntPtr.Zero) return None;
                var v = Vtbl(fsr);
                byte supported = 0, enabled = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[3])(fsr, &supported);
                if (supported == 0) return None;
                if (on is bool o) Log("FSR 4.1", ((delegate* unmanaged<IntPtr, byte, int>)v[5])(fsr, (byte)(o ? 1 : 0)));
                ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(fsr, &enabled);
                return new Feature(true, enabled != 0);
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] FSR 4.1: {ex.Message}"); return None; }
            finally { Release(fsr); Release(gpu); Release(list); Release(svc3); Release(svc); }
        }

        /// <summary>Fluid Motion Frames: IADLX3DSettingsServices1 slot 17; IsSupported 3, IsEnabled 4, SetEnabled 5.</summary>
        private static Feature FrameGen(bool? on)
        {
            IntPtr svc = Services(), svc1 = IntPtr.Zero, afmf = IntPtr.Zero;
            try
            {
                if (svc == IntPtr.Zero) return None;
                fixed (char* iid = "IADLX3DSettingsServices1")
                    if (!Ok(((delegate* unmanaged<IntPtr, char*, IntPtr*, int>)Vtbl(svc)[2])(svc, iid, &svc1)) || svc1 == IntPtr.Zero) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(svc1)[17])(svc1, &afmf)) || afmf == IntPtr.Zero) return None;
                var v = Vtbl(afmf);
                byte supported = 0, enabled = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[3])(afmf, &supported);
                if (supported == 0) return None;
                if (on is bool o) Log("frame generation", ((delegate* unmanaged<IntPtr, byte, int>)v[5])(afmf, (byte)(o ? 1 : 0)));
                ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(afmf, &enabled);
                return new Feature(true, enabled != 0);
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] frame generation: {ex.Message}"); return None; }
            finally { Release(afmf); Release(svc1); Release(svc); }
        }

        /// <summary>
        /// Radeon Image Sharpening on the first GPU: IADLXSystem::GetGPUs (1), list Size (3) / At_GPUList (11),
        /// services GetImageSharpening (6); IsSupported 3, IsEnabled 4, range 5, get 6, SetEnabled 7, set 8.
        /// </summary>
        private static Feature Sharpening(bool? on, int? sharpness)
        {
            IntPtr svc = Services(), list = IntPtr.Zero, gpu = IntPtr.Zero, ris = IntPtr.Zero;
            try
            {
                if (svc == IntPtr.Zero) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(_system)[1])(_system, &list)) || list == IntPtr.Zero) return None;
                if (((delegate* unmanaged<IntPtr, uint>)Vtbl(list)[3])(list) == 0) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Vtbl(list)[11])(list, 0, &gpu)) || gpu == IntPtr.Zero) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Vtbl(svc)[6])(svc, gpu, &ris)) || ris == IntPtr.Zero) return None;
                var v = Vtbl(ris);
                byte supported = 0, enabled = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[3])(ris, &supported);
                if (supported == 0) return None;
                if (on is bool o) Log("image sharpening", ((delegate* unmanaged<IntPtr, byte, int>)v[7])(ris, (byte)(o ? 1 : 0)));
                IntRange range;
                ((delegate* unmanaged<IntPtr, IntRange*, int>)v[5])(ris, &range);
                if (sharpness is int s) Log("sharpening amount", ((delegate* unmanaged<IntPtr, int, int>)v[8])(ris, Math.Clamp(s, range.Min, range.Max)));
                int sharp = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(ris, &enabled);
                ((delegate* unmanaged<IntPtr, int*, int>)v[6])(ris, &sharp);
                return new Feature(true, enabled != 0, sharp, range.Min, range.Max);
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] image sharpening: {ex.Message}"); return None; }
            finally { Release(ris); Release(gpu); Release(list); Release(svc); }
        }

        /// <summary>
        /// Frame Rate Target Control on the first GPU: services GetFrameRateTargetControl (9); IsSupported 3, IsEnabled 4,
        /// range 5, get 6, SetEnabled 7, set 8. The order of the writes: <see cref="AmdSoftwareRules.WriteLimit"/>.
        /// </summary>
        private static FrameRate FrameRateTarget(bool? on, int? fps)
        {
            IntPtr svc = Services(), list = IntPtr.Zero, gpu = IntPtr.Zero, frtc = IntPtr.Zero;
            try
            {
                if (svc == IntPtr.Zero) return NoLimit;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(_system)[1])(_system, &list)) || list == IntPtr.Zero) return NoLimit;
                if (((delegate* unmanaged<IntPtr, uint>)Vtbl(list)[3])(list) == 0) return NoLimit;
                if (!Ok(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Vtbl(list)[11])(list, 0, &gpu)) || gpu == IntPtr.Zero) return NoLimit;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Vtbl(svc)[9])(svc, gpu, &frtc)) || frtc == IntPtr.Zero) return NoLimit;
                var v = Vtbl(frtc);
                byte supported = 0, enabled = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[3])(frtc, &supported);
                if (supported == 0) return NoLimit;
                IntRange range;
                ((delegate* unmanaged<IntPtr, IntRange*, int>)v[5])(frtc, &range);
                IntPtr limit = frtc;
                int min = range.Min, max = range.Max;
                var write = (delegate* unmanaged<IntPtr, int, int>)v[8];
                var turn = (delegate* unmanaged<IntPtr, byte, int>)v[7];
                if (!AmdSoftwareRules.WriteLimit(on, fps is int f && f > 0 ? f : null,
                    n => Said("frame rate limit", write(limit, max >= min && max > 0 ? Math.Clamp(n, min, max) : n)),
                    o => Said("frame rate limit " + (o ? "on" : "off"), turn(limit, (byte)(o ? 1 : 0))))) _refused = true;
                int current = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(frtc, &enabled);
                ((delegate* unmanaged<IntPtr, int*, int>)v[6])(frtc, &current);
                System.Threading.Volatile.Write(ref _frameLimitSeen, enabled != 0 ? current : 0);
                return new FrameRate(true, enabled != 0, current, range.Min, range.Max);
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] frame rate limit: {ex.Message}"); return NoLimit; }
            finally { Release(frtc); Release(gpu); Release(list); Release(svc); }
        }

        private static void Log(string what, int result)
        {
            if (!Said(what, result)) _refused = true;
        }

        private static bool Said(string what, int result)
        {
            DebugLogger.Log(Ok(result) ? $"[AMD] {what} set" : $"[AMD] setting {what} failed ({result})");
            return Ok(result);
        }
    }
}
