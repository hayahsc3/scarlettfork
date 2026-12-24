using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Windows' own power mode (Settings → System → Power) and the processor's energy performance preference (EPP: 0 favours
    /// performance, 100 saving power), each for battery and plugged in. One choice for the whole device, kept by Windows, so
    /// nothing is applied at start or as games change. They are Windows' settings and not the firmware's: no administrator
    /// is asked, and they can be changed whoever controls performance. EPP belongs to the power mode in use, or to the
    /// power plan where that has none or takes no modes (<see cref="WindowsPowerRules.EppScheme"/>), so another mode brings
    /// its own value; it is written for every kind of core (<see cref="EppSchemes"/>). Other handheld software writes EPP too
    /// and leaves it behind, so as Scarlett takes control every mode goes to the player's choice or the device's default
    /// (<see cref="Settle"/>).
    /// </summary>
    internal static class WindowsPower
    {
        private static Guid _subgroup = new("54533251-82be-4824-96c1-47b60b740d00"); // processor power management
        // Energy performance preference, for the cores of efficiency class 0, 1 and 2.
        private static readonly Guid[] EppOfClass =
        {
            new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863"), new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864"), new("36687f9e-e3a5-4dbf-b1dc-15eb381c6865"),
        };
        private static Guid _noSubgroup = new("fea3413e-7e05-4911-9a71-700331f1c294"), _planType = new("245d8541-3943-4422-b025-13a784f679b7");
        private const string Refused = "Windows didn't accept the power change", SaverOn = "Energy saver is on";
        /// <summary>CPU boost's lock: both write the plans, and a plan switch (<see cref="CpuBoost.FollowAndActivate"/>) must find them done.</summary>
        private static object Gate => CpuBoost.Gate;

        /// <summary>
        /// The player has it (<see cref="WindowsPowerRules.Offered"/>), on the channel chosen now. Asked before anything here
        /// is shown, read or written; <see cref="Settle"/> and <see cref="Follow"/>, which nobody presses, ask it themselves.
        /// </summary>
        public static bool Offered => WindowsPowerRules.Offered(PowerService.Supported, ExperimentalFeatures.Channel);

        /// <summary>The power mode chosen for a power source (a <see cref="WindowsPowerRules.Modes"/> id, or <see cref="WindowsPowerRules.Other"/>), or null when it can't be read.</summary>
        public static string? Mode(PowerSource source) => Try("reading the mode", () => ReadMode(source) is Guid mode ? WindowsPowerRules.IdOf(mode) : null);

        /// <summary>What decides in place of the player's choice for a power source (<see cref="WindowsPowerRules.HeldBy"/>), or null.</summary>
        public static string? HeldBy(PowerSource source) => Try("reading what decides", () =>
            WindowsPowerRules.HeldBy(EnergySaver.On, source == PowerService.Source, ActivePlan() is not Guid plan || TakesModes(plan, source)));

        /// <summary>Choose the power mode for a power source. Returns an error, or null.</summary>
        public static string? SetMode(PowerSource source, string? id)
        {
            int i = WindowsPowerRules.IndexOf(id);
            if (i < 0) return "Not a Windows power mode";
            if (HeldBy(source) is { } held) return held == WindowsPowerRules.Saver ? SaverOn : "The power plan in use has no power modes";
            return Try("changing the mode", () =>
            {
                lock (Gate)
                {
                    var mode = WindowsPowerRules.Modes[i].Mode;
                    uint r = source == PowerSource.Plugged ? PowerSetUserConfiguredACPowerMode(ref mode) : PowerSetUserConfiguredDCPowerMode(ref mode);
                    DebugLogger.Log($"[WindowsPower] mode {source}: {id} ({r})");
                    return r == 0 && ReadMode(source) == mode ? null : Refused;
                }
            }, Refused);
        }

        /// <summary>The EPP in use for a power source (0–100; the fastest cores', <see cref="EppSchemes.Shown"/>), or null when it can't be read.</summary>
        public static int? Epp(PowerSource source) => Try("reading EPP", () => Scheme(source) is Guid at ? Schemes.Shown(at, Plugged(source)) : null);

        /// <summary>The EPP where it is shown as the CPU / GPU balance: null without integrated graphics, which have no part in it.</summary>
        public static int? Balance(PowerSource source) => IntegratedGpu.Present ? Epp(source) : null;

        /// <summary>Set the EPP in use for a power source. Returns an error, or null.</summary>
        public static string? SetEpp(PowerSource source, int epp) => Try("changing EPP", () =>
        {
            if (HeldBy(source) == WindowsPowerRules.Saver) return SaverOn;
            epp = Math.Clamp(epp, 0, WindowsPowerRules.EppMax);
            lock (Gate)
            {
                if (Scheme(source) is not Guid at) return Refused;
                bool all = Schemes.Set(at, Plugged(source), epp);
                SettingsStore.Save();
                ReapplyAfterSteps();
                return all ? null : Refused;
            }
        }, Refused);

        private const int StepsEndMs = 200;
        private static int _steps;

        /// <summary>
        /// The balance is a slider: held or dragged, it moves through up to twenty values at once. The plan is made active
        /// again (<see cref="CpuBoost.ReapplySoon"/>, which reads the screen's brightness each time and holds
        /// <see cref="Gate"/>, for which the next step would wait) once they stop, not at each.
        /// </summary>
        private static void ReapplyAfterSteps()
        {
            int step = Interlocked.Increment(ref _steps);
            _ = Task.Delay(StepsEndMs).ContinueWith(_ => { if (step == Volatile.Read(ref _steps)) CpuBoost.ReapplySoon(); }, TaskScheduler.Default);
        }

        /// <summary>
        /// A plan is about to become active (<see cref="CpuBoost.FollowAndActivate"/>, a ROG Ally's as its power limit
        /// changes): the balance chosen for the plan before it goes along, so it doesn't jump with the watts.
        /// </summary>
        public static void Follow(Guid plan) => Try("following the plan change", () =>
        {
            if (!Offered) return false;
            lock (Gate)
            {
                bool any = Schemes.Follow(plan);
                if (any) SettingsStore.Save();
                return any;
            }
        });

        /// <summary>
        /// Scarlett has control: the balance of every power mode becomes the player's choice, or the device's default, in place
        /// of what the software before it left there (a Legion Go 2's Balanced was at 0, its default 20 plugged in), which is
        /// remembered. Only as control changes hands: who gave it to Scarlett earlier keeps the balances they have. Not where
        /// the balance isn't shown. The mode itself is the player's and stays.
        /// </summary>
        public static void Settle() => Try("settling EPP", () =>
        {
            if (!Offered || !IntegratedGpu.Present) return false;
            lock (Gate)
            {
                var (any, all) = Schemes.Settle(WindowsPowerRules.ToSettle(ActivePlan()));
                if (any)
                {
                    SettingsStore.Save();
                    CpuBoost.ReapplySoon();
                }
                DebugLogger.Log($"[WindowsPower] balances {(any ? "set to the choices and defaults" : "as chosen or default already")}{(all ? "" : ", not all taken")}");
                return any;
            }
        });

        /// <summary>Whether the EPP in use for a power source isn't its default, whoever changed it (<see cref="ResetEpp"/>).</summary>
        public static bool EppDiffers(PowerSource source) => Try("comparing EPP", () => Scheme(source) is Guid at && Schemes.Differs(at, Plugged(source)));

        /// <summary>The EPP in use for a power source back to its default (<see cref="EppSchemes.Reset"/>). Returns an error, or null.</summary>
        public static string? ResetEpp(PowerSource source) => Try("resetting EPP", () =>
        {
            lock (Gate)
            {
                if (Scheme(source) is not Guid at) return Refused;
                bool all = Schemes.Reset(at, Plugged(source));
                SettingsStore.Save();
                CpuBoost.ReapplySoon();
                return all ? null : Refused;
            }
        }, Refused);

        private static Guid? ReadMode(PowerSource source)
        {
            uint r = source == PowerSource.Plugged ? PowerGetUserConfiguredACPowerMode(out var mode) : PowerGetUserConfiguredDCPowerMode(out mode);
            return r == 0 ? mode : null;
        }

        /// <summary>Where the EPP in use for a power source is kept: the power mode, or the power plan.</summary>
        private static Guid? Scheme(PowerSource source)
        {
            if (ActivePlan() is not Guid plan) return null;
            bool takesModes = TakesModes(plan, source);
            // Without power modes the plan's own counts, whether the mode can be read or not.
            if ((takesModes ? ReadMode(source) : Guid.Empty) is not Guid mode) return null;
            return WindowsPowerRules.EppScheme(mode, plan, takesModes);
        }

        private static bool TakesModes(Guid plan, PowerSource source) =>
            WindowsPowerRules.TakesModes(Read(plan, Plugged(source), ref _noSubgroup, ref _planType));

        private static bool Plugged(PowerSource source) => source == PowerSource.Plugged;

        /// <summary>What to write and to remember: under <see cref="Gate"/>.</summary>
        private static EppSchemes Schemes => new(SettingsStore.Data.EppBefore, SettingsStore.Data.EppChosen, ProcessorClasses.Present, ReadEpp, ReadDefaultEpp, WriteEpp);

        private static int? ReadEpp(Guid scheme, bool plugged, int cores)
        {
            var epp = EppOfClass[cores];
            return Read(scheme, plugged, ref _subgroup, ref epp);
        }

        /// <summary>The device's default: its maker's where they gave one, or else Windows' own.</summary>
        private static int? ReadDefaultEpp(Guid scheme, bool plugged, int cores)
        {
            var epp = EppOfClass[cores];
            uint r = plugged
                ? PowerReadACDefaultIndex(IntPtr.Zero, ref scheme, ref _subgroup, ref epp, out uint value)
                : PowerReadDCDefaultIndex(IntPtr.Zero, ref scheme, ref _subgroup, ref epp, out value);
            return r == 0 && value <= WindowsPowerRules.EppMax ? (int)value : null;
        }

        private static int? Read(Guid scheme, bool plugged, ref Guid subgroup, ref Guid setting)
        {
            uint r = plugged
                ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out uint value)
                : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out value);
            return r == 0 ? (int)value : null;
        }

        private static bool WriteEpp(Guid scheme, bool plugged, int cores, int epp)
        {
            var setting = EppOfClass[cores];
            int? was = ReadEpp(scheme, plugged, cores);
            uint r = plugged
                ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref _subgroup, ref setting, (uint)epp)
                : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref _subgroup, ref setting, (uint)epp);
            DebugLogger.Log($"[WindowsPower] EPP {WindowsPowerRules.SourceKey(plugged)}, {scheme}, cores of class {cores}: {was} -> {epp} ({r})");
            return r == 0;
        }

        private static Guid? ActivePlan()
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0) return null;
            try { return Marshal.PtrToStructure<Guid>(ptr); }
            finally { LocalFree(ptr); }
        }

        private static T? Try<T>(string what, Func<T?> work, T? failed = default)
        {
            try { return work(); }
            catch (Exception ex)
            {
                LogOnce($"{what} failed: {ex.Message}");
                return failed;
            }
        }

        private static readonly ConcurrentDictionary<string, byte> _logged = new();

        /// <summary>For what is read again and again (the Command Center's state every second): each line only once.</summary>
        internal static void LogOnce(string line)
        {
            if (_logged.TryAdd(line, 0)) DebugLogger.Log("[WindowsPower] " + line);
        }

        [DllImport("powrprof.dll")] private static extern uint PowerGetUserConfiguredACPowerMode(out Guid mode);
        [DllImport("powrprof.dll")] private static extern uint PowerGetUserConfiguredDCPowerMode(out Guid mode);
        [DllImport("powrprof.dll")] private static extern uint PowerSetUserConfiguredACPowerMode(ref Guid mode);
        [DllImport("powrprof.dll")] private static extern uint PowerSetUserConfiguredDCPowerMode(ref Guid mode);
        [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerReadACDefaultIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerReadDCDefaultIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
    }
}
