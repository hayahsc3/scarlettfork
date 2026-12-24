using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Power control on the ROG Ally models: Armoury Crate is first switched to the mode whose ceiling is high enough
    /// (Silent / Performance / Turbo, "PD" variants when charging; low modes cap power in firmware regardless of
    /// what's written), then the exact limits are written through ASUS's ACPI interface and re-applied every few
    /// seconds so Armoury Crate can't drift them back.
    /// </summary>
    internal sealed class AllyPower : IPowerBackend
    {
        private readonly AllyModel _model;
        private volatile bool _switchingPlan;
        private Guid? _planBeforeScarlett;
        private static Dictionary<string, Guid>? _plans;
        /// <summary>Development preview on a PC that isn't an Ally: say what would be done, do nothing.</summary>
        private readonly bool _preview = AllyModel.PreviewBoard != null;

        /// <summary>The firmware value of the fan mode this session wrote last (<see cref="FanProfiles"/>), or null.</summary>
        private int? _fanWritten;
        /// <summary>Power was handed back, control changed hands or the device slept since <see cref="_fanWritten"/>: the fan mode is written again.</summary>
        private volatile bool _fanStale;
        /// <summary>The watts whose mode Automatic follows: the last full apply's (<see cref="SwitchModeThenApplyAsync"/>), 0 before one.</summary>
        private volatile int _fanWatts;
        private readonly Lazy<bool> _fanProfiles;

        private AllyPower(AllyModel model)
        {
            _model = model;
            // The same presence check the Linux asus-wmi driver makes before it offers platform profiles.
            _fanProfiles = new(() =>
            {
                if (_preview) { DebugLogger.Log("[Power] fan profiles: available (preview)"); return true; }
                bool present = AsusAcpi.IsPresent(AsusAcpi.PerformanceMode);
                // The raw status too: whether the firmware has the setting at all, and what it reports.
                var status = AsusAcpi.Get(AsusAcpi.PerformanceMode);
                DebugLogger.Log($"[Power] fan profiles: {(present ? "available" : "not offered by this device")} (mode setting 0x{AsusAcpi.PerformanceMode:X8} status {(status is int s ? "0x" + s.ToString("X8") : "no answer")})");
                return present;
            });
        }

        /// <summary>
        /// The Ally this device is: a recognized one, or a newer one Scarlett doesn't know yet, with safe limits
        /// (<see cref="AllyModel.UnrecognizedMaxWatts"/>). Null on anything else: other ASUS machines expose the
        /// same interface with different safe ranges.
        /// </summary>
        internal static AllyPower? Detect() => (AllyModel.Current ?? AllyModel.Unrecognized) is { } model ? new AllyPower(model) : null;

        public string DeviceName => _model.Name;
        public string OemSoftware => "Armoury Crate";
        public int MaxWatts => _model.MaxWatts;
        public int MinWatts => _model.LowestWatts;
        /// <summary>
        /// Armoury Crate's modes at this model's own watts (the original Ally's Silent is 10 W, not the Ally X's 13 W): the
        /// plan a limit runs in is the lowest whose cap covers it (<see cref="PowerService.ModeFor(int)"/>).
        /// </summary>
        public (string Name, int Watts)[] Presets => _model.Presets;
        public TimeSpan Enforce => TimeSpan.FromSeconds(5);
        public bool Busy => _switchingPlan;

        // ASUS's ATKACPI driver ships with every Ally; it's only missing when ASUS's software was removed.
        public string? Unavailable() => _preview || AsusAcpi.Available ? null : L10n.Get("PowerUnavailableNoAsusDriver");

        /// <summary>
        /// Other tools write 5 W through the same interface on Ally handhelds; whether the firmware takes it shows in the
        /// write's answer, and a rejection falls back to 7 W (<see cref="PowerService.LimitWritten"/>).
        /// </summary>
        public bool LowerDarkLimit => true;

        public BoostTable? MakersLimits(PowerSource source) => _model.MakersLimits(source);
        public bool CanBoost => MakersLimits(PowerSource.Battery) != null || MakersLimits(PowerSource.Plugged) != null;

        public void Apply(BoostLimits limits, PowerSource source, bool changed, int floor, string? level)
        {
            if (_preview) { if (changed) DebugLogger.Log($"[Power] preview: would switch Armoury Crate's mode and write {limits} W"); }
            else if (changed)
            {
                // Off the UI thread from the start: finding the plan runs powercfg the first time (up to 3 s), and the
                // switch is a call into Windows' power service, both at every change of game, a resume's too. Busy from
                // here on, so PowerService.Tick neither starts a second switch nor queues a limit write meanwhile.
                _switchingPlan = true;
                _pending = Task.Run(() => SwitchModeThenApplyAsync(limits, source, floor, limits.Steady));
            }
            else _pending = QueueEnforce(limits, floor); // enforce exact limits
        }

        /// <summary>
        /// A limit chosen by Dynamic or Battery life, which move it every few seconds. Entering, the full path once, in the
        /// Armoury Crate plan and fan mode for the model's maximum (<see cref="AllyModel.MaxWatts"/>): low modes cap power in
        /// firmware whatever is written, so the ways run in the plan whose ceiling covers the whole range, and every limit
        /// in it can then be reached by writing the three limits alone, with no plan switch, no 1.5 s wait and no fan mode
        /// write per move. Whether that plan's fan behaviour is acceptable at low limits is unverified on a device.
        /// </summary>
        public void ApplyDynamic(int watts, PowerSource source, bool entering, bool changed, int floor)
        {
            if (entering)
            {
                if (_preview) { DebugLogger.Log($"[Power] preview: would switch Armoury Crate's mode for {_model.MaxWatts} W and write {watts} W (a way of control)"); return; }
                _switchingPlan = true;
                _pending = Task.Run(() => SwitchModeThenApplyAsync(BoostLimits.Level(watts), source, floor, _model.MaxWatts));
            }
            // Every write a way starts is the pending one too, so closing waits for it (PendingWrite).
            else if (!_preview) _pending = QueueEnforce(BoostLimits.Level(watts), floor);
        }

        // The last Apply's work: the mode switch with its limit write after it, or the limit write alone.
        private volatile Task _pending = Task.CompletedTask;

        public Task PendingWrite => _pending;

        private Task _writes = Task.CompletedTask;

        /// <summary>
        /// The driver calls take a few milliseconds and the limits are re-applied every few seconds: write them in order
        /// on a pool thread, so the UI thread doesn't drop frames each time.
        /// </summary>
        private Task QueueWriteLimits(BoostLimits limits, int floor) =>
            _writes = _writes.ContinueWith(_ =>
            {
                try { WriteLimits(limits, floor); }
                catch (Exception ex) { DebugLogger.Log($"[Power] writing limits failed: {ex.Message}"); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

        /// <summary>The fan mode, on the same queue as the limits so it always lands before the ones that follow it.</summary>
        private void QueueWriteFanMode(int watts) =>
            _writes = _writes.ContinueWith(_ =>
            {
                try { WriteFanMode(watts); }
                catch (Exception ex) { DebugLogger.Log($"[Power] writing the fan mode failed: {ex.Message}"); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

        /// <summary>
        /// The limits again, or a way's move, without the full path. The fan mode goes first only when it may have been lost
        /// (<see cref="Woke"/>); Restore and ControlChanged are followed by a full apply, which writes it anyway.
        /// </summary>
        private Task QueueEnforce(BoostLimits limits, int floor)
        {
            if (_fanStale && _fanWatts > 0) QueueWriteFanMode(_fanWatts);
            return QueueWriteLimits(limits, floor);
        }

        /// <summary>
        /// The firmware may have gone back to the mode it starts in (after hibernate it has started again): the fan mode is
        /// written with the next limits, a few seconds later so the firmware is up first, as the lights wait too.
        /// </summary>
        public void Woke() => _ = Task.Delay(3000).ContinueWith(_ => _fanStale = true, TaskScheduler.Default);

        public void ControlChanged()
        {
            _planBeforeScarlett = null;
            // The software that had the device in between may have set its own mode: the fan mode is written again.
            _fanStale = true;
        }

        /// <summary>Whether this device offers the firmware's fan profiles (an Ally whose firmware has the mode setting).</summary>
        internal static bool FanProfilesAvailable => PowerService.Backend is AllyPower ally && ally._fanProfiles.Value;

        /// <summary>
        /// Choose the fan mode (a <see cref="FanProfiles"/> id). Saved, then written with the power limits the next time
        /// Scarlett applies them, which is straight away. Returns an error, or null.
        /// </summary>
        internal static string? SetFanMode(string? id)
        {
            if (!FanProfilesAvailable) return "This device doesn't offer fan profiles";
            if (!PowerService.ScarlettControl) return "Fan mode needs Scarlett to control performance";
            string choice = FanProfiles.Normalize(id);
            if (FanProfiles.Normalize(SettingsStore.Data.FanMode) == choice) return null;
            SettingsStore.Data.FanMode = choice;
            SettingsStore.Save();
            DebugLogger.Log($"[Power] fan mode → {choice}");
            PowerService.Reapply();
            return null;
        }

        // Scarlett's widget stays in Game Bar's device slot unless Armoury Crate itself gets the device (ChangeScript).
        public Task<bool> SetOemSoftwareEnabledAsync(bool enabled, bool scarlett, string others, Action<string>? onStep = null)
        {
            if (!_preview) return ArmouryCrateServices.SetEnabledAsync(enabled, scarlettWidget: !enabled, others, onStep);
            DebugLogger.Log($"[Power] preview: would switch Armoury Crate {(enabled ? "back on" : "off")} (admin prompt)");
            return Task.FromResult(true);
        }

        public string? TakenBackReason() => _preview ? null : ArmouryCrateServices.TakenBackReason();

        public bool OemSoftwareSwitchedOff() => ArmouryCrateServices.SwitchedOff();

        /// <summary>
        /// The fan mode, written before the limits that follow it: writing the firmware's mode can load that mode's own
        /// limits, which the limits written next replace. Under Automatic it is the mode <paramref name="watts"/> stands
        /// for (<see cref="FanProfiles.ToWrite"/>).
        /// </summary>
        private void WriteFanMode(int watts)
        {
            if (!_fanProfiles.Value) return;
            string choice = FanProfiles.Normalize(SettingsStore.Data.FanMode);
            string mode = PowerService.ModeFor(watts);
            // Taken back before the write, so a wake while it is under way still counts.
            bool stale = _fanStale;
            _fanStale = false;
            if (FanProfiles.ToWrite(choice, mode, _fanWritten, stale) is not int policy) return;
            var answer = AsusAcpi.Write(AsusAcpi.PerformanceMode, policy);
            string what = choice == FanProfiles.Automatic ? $"automatic, following {mode}" : choice;
            if (answer == 1)
            {
                _fanWritten = policy;
                DebugLogger.Log($"[Power] fan mode {what}: wrote policy {policy}, firmware took it");
                return;
            }
            // Not taken: leave what was remembered, so the next change asks again (the next check, after a wake).
            if (stale) _fanStale = true;
            DebugLogger.Log($"[Power] fan mode {what}: wrote policy {policy}, not taken ({answer?.ToString() ?? "no answer"})");
        }

        private void WriteLimits(BoostLimits limits, int floor)
        {
            var fitted = _model.PowerLimits(limits, floor);
            // Told before it is written; a boost nothing would take off after a crash isn't written.
            if (!BoostGuard.Tell(fitted)) fitted = BoostLimits.Level(fitted.Steady);
            int steady = fitted.Steady;
            _written = fitted;
            var write = WriteThree(fitted) with { Asked = limits.Steady };
            PowerService.LimitWritten(write);
            // The lowest limits are untried on some models. One the firmware refuses would leave the last limit in force, a
            // Turbo's for all Scarlett knows: the lowest every Ally takes instead.
            if (write.Accepted || steady >= AllyModel.StandardMinWatts) return;
            int lowest = AllyModel.StandardMinWatts;
            WriteThree(_written = BoostLimits.Level(lowest));
            if (_refused == steady) return;
            _refused = steady;
            DebugLogger.Log($"[Power] the firmware refused {steady} W: {lowest} W written instead");
        }

        /// <summary>The three limits to the firmware, and its answers: the only place they are written.</summary>
        internal static Sleep.LimitWrite WriteThree(BoostLimits limits) => new(limits.Steady, limits.Steady, limits.Slow, limits.Fast,
            AsusAcpi.Write(AsusAcpi.SustainedLimit, limits.Steady),
            AsusAcpi.Write(AsusAcpi.SlowBoostLimit, limits.Slow),
            AsusAcpi.Write(AsusAcpi.FastBoostLimit, limits.Fast));

        /// <summary>The limits last written.</summary>
        private BoostLimits _written;

        /// <summary>
        /// The last limit without its boost, now: Scarlett closes, or stops setting limits, and would leave it in the
        /// firmware. Queued behind any write still under way, so it is the last one.
        /// </summary>
        public Task TakeBoostOff() => _writes = _writes.ContinueWith(_ =>
        {
            if (!_written.Boosts) return;
            try
            {
                _written = BoostLimits.Level(_written.Steady);
                var write = WriteThree(_written);
                BoostGuard.Tell(_written);
                DebugLogger.Log($"[Power] the boost is taken off: {write.Describe()}");
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] taking the boost off failed: {ex.Message}"); }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

        /// <summary>The limit last found refused, said once (write thread).</summary>
        private int _refused;

        /// <summary>
        /// Low Armoury Crate modes cap power in firmware, so first pick the mode whose ceiling covers the target,
        /// give Armoury Crate a moment to apply it, then write our exact limits on top. On a pool thread, with
        /// <see cref="Busy"/> set by <see cref="Apply"/> and cleared once the writes are queued. The plan and the fan
        /// mode follow <paramref name="planWatts"/>: the target itself, or the model's maximum for a way of control
        /// (<see cref="ApplyDynamic"/>).
        /// </summary>
        private async Task SwitchModeThenApplyAsync(BoostLimits wanted, PowerSource source, int floor, int planWatts)
        {
            Task limits;
            try
            {
                var mode = PowerService.ModeFor(planWatts);
                var found = PlanFor(mode, source);
                if (found is { } plan && ActivePlan() is Guid current && current != plan.Plan)
                {
                    _planBeforeScarlett ??= current;
                    // CPU boost turned off stays off in the plan that becomes active (under CPU boost's own lock, as a
                    // game preset may be changing boost on its worker at the same moment).
                    CpuBoost.FollowAndActivate(plan.Plan);
                    DebugLogger.Log($"[Power] Armoury Crate mode → {plan.Name}");
                    await Task.Delay(1500);
                }
                // The fan mode first (it can reset the limits), then the exact limits on top of that mode's headroom.
                _fanWatts = planWatts;
                QueueWriteFanMode(planWatts);
                limits = QueueWriteLimits(wanted, floor);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] switching Armoury Crate's mode failed: {ex.Message}");
                return;
            }
            finally { _switchingPlan = false; }
            await limits;
            PowerService.MarkApplied();
        }

        public void Restore()
        {
            // A limit write still queued must not land after the plan that hands power back (rare, and a few ms at most).
            // Where Armoury Crate is switched off, nothing sets limits of its own after this: no boost is left behind.
            try { (_preview ? _writes : TakeBoostOff()).Wait(250); } catch { }
            // Whatever takes the power back may set its own mode: the fan mode is written again next time.
            _fanStale = true;
            if (_preview) DebugLogger.Log("[Power] preview: would give power back to Armoury Crate");
            else
            {
                // Without a plan of its own to go back to, the active one is made active again: Armoury Crate then re-applies
                // its own mode limits. Off the UI thread, as keeping the brightness reads the display; busy until it is done.
                var before = _planBeforeScarlett;
                _planBeforeScarlett = null;
                _switchingPlan = true;
                _pending = Task.Run(() =>
                {
                    try
                    {
                        // CPU boost turned off stays off in the plan that comes back, as in every plan Scarlett switches to
                        // (nothing to do once control was handed over: the choice is forgotten then, CpuBoost.Release).
                        if ((before ?? ActivePlan()) is Guid plan) CpuBoost.FollowAndActivate(plan);
                    }
                    catch (Exception ex) { DebugLogger.Log($"[Power] giving the power plan back failed: {ex.Message}"); }
                    finally { _switchingPlan = false; }
                });
            }
        }

        /// <summary>Power plans by name (Armoury Crate creates Silent / Performance / Turbo and "PD" variants).</summary>
        private static Dictionary<string, Guid> Plans()
        {
            if (_plans != null) return _plans;
            var result = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("powercfg.exe", "/list") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                using var p = System.Diagnostics.Process.Start(psi)!;
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(output, @"([0-9a-fA-F\-]{36})\s+\(([^)]+)\)"))
                    if (Guid.TryParse(m.Groups[1].Value, out var guid)) result[m.Groups[2].Value.Trim()] = guid;
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] can't list power plans: {ex.Message}"); }
            DebugLogger.Log($"[Power] power plans: {string.Join(", ", result.Keys)}");
            return _plans = result;
        }

        // Windows' own plans: "High performance" and "Ultimate Performance" must never stand in for Armoury Crate's Performance.
        private static readonly HashSet<Guid> WindowsPlans = new()
        {
            new("381b4222-f694-41f0-9685-ff5bb260df2e"), // Balanced
            new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"), // High performance
            new("a1841308-3541-4fab-bc81-f71556f20b4a"), // Power saver
            new("e9a42b02-d5df-448d-aa00-03f14749eb61"), // Ultimate Performance
        };

        private static readonly HashSet<string> _missingPlans = new();

        /// <summary>
        /// The Armoury Crate plan for a mode. Exact names first ("PD Turbo" plugged in, then "Turbo"); otherwise any
        /// non-Windows plan with the mode as a whole word (e.g. "ROG Turbo"), so a model that names them a little
        /// differently still gets its mode switched. Logged once per mode when none fits.
        /// </summary>
        internal static (string Name, Guid Plan)? PlanFor(string mode, PowerSource source)
        {
            var plans = Plans();
            bool plugged = source == PowerSource.Plugged;
            if (plugged && plans.TryGetValue("PD " + mode, out var pd)) return ("PD " + mode, pd);
            if (plans.TryGetValue(mode, out var exact)) return (mode, exact);

            bool HasWord(string name, string word) =>
                System.Text.RegularExpressions.Regex.IsMatch(name, $@"\b{System.Text.RegularExpressions.Regex.Escape(word)}\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var candidates = plans.Where(p => !WindowsPlans.Contains(p.Value) && HasWord(p.Key, mode)).ToList();
            foreach (var (name, guid) in candidates)
                if (plugged && HasWord(name, "PD")) return (name, guid);
            foreach (var (name, guid) in candidates)
                if (!HasWord(name, "PD")) return (name, guid);

            if (_missingPlans.Add(mode + "/" + source))
                DebugLogger.Log($"[Power] no Armoury Crate plan for {mode} {PowerService.SourceName(source)}; mode not switched (plans: {string.Join(", ", plans.Keys)})");
            return null;
        }

        internal static bool SetActivePlan(Guid plan) => PowerSetActiveScheme(IntPtr.Zero, ref plan) == 0;

        internal static Guid? ActivePlan()
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0) return null;
            var g = Marshal.PtrToStructure<Guid>(ptr);
            LocalFree(ptr);
            return g;
        }

        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid guid);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
    }
}
