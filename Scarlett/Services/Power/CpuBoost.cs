using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// CPU boost: the "Processor performance boost mode" setting of Windows' power plans, for both power sources.
    /// One choice for the whole device, not per game: it lives in the power plans, which Windows keeps, so following
    /// games around would rewrite plans at every game switch and leave them changed if Scarlett stopped mid-game.
    /// Scarlett moves between power plans as the power limit changes (<see cref="AllyPower"/>), so boost turned off
    /// is written to each plan before it becomes active (<see cref="Follow"/>), and each plan's own values are kept
    /// in settings to be put back when boost is turned on again or control is handed back (<see cref="Release"/>).
    /// While a game starts with Quick launch on, boost is lent to it over the player's choice (<see cref="LendToLaunch"/>).
    /// What is written and remembered is <see cref="CpuBoostPlans"/>'.
    /// Read and written through powrprof rather than powercfg: no process per read, and no parsing of its output,
    /// which Windows translates.
    /// </summary>
    internal static class CpuBoost
    {
        private static Guid _subgroup = new("54533251-82be-4824-96c1-47b60b740d00"); // processor power management
        private static Guid _setting = new("be337238-0d82-4146-a960-4f3749d470c7");  // processor performance boost mode
        /// <summary>Held over every change to the plans' values and the plan switch: <see cref="WindowsPower"/>'s EPP takes it too.</summary>
        internal static readonly object Gate = new();

        /// <summary>Whether the active plan lets the processor boost on the current power source, or null when it can't be read. The player's choice, also while a launch has boost.</summary>
        public static bool? Get()
        {
            try
            {
                if (ActivePlan() is not Guid plan || Plans.Chosen(plan) is not { } v) return null;
                return BoostIndex.IsOn(PowerService.Source == PowerSource.Plugged ? v.Ac : v.Dc);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Boost] read failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>Turn boost on or off in the active plan (both power sources). Returns an error, or null.</summary>
        public static string? Set(bool on)
        {
            try
            {
                lock (Gate)
                {
                    if (ActivePlan() is not Guid plan) return "Windows didn't say which power plan is active";
                    Plans.Choose(plan, on, _lent);
                }
                ReapplySoon();
                DebugLogger.Log($"[Boost] {(on ? "on" : "off")}");
                return Get() == on ? null : "Windows didn't accept the CPU boost change";
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Boost] change failed: {ex.Message}");
                return "Windows didn't accept the CPU boost change";
            }
        }

        /// <summary>A plan is about to become active: with boost turned off, it gets boost off too (activating it applies that); on, while a launch has boost.</summary>
        public static void Follow(Guid plan)
        {
            try
            {
                lock (Gate)
                {
                    Plans.Follow(plan, _lent);
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Boost] following the plan change failed: {ex.Message}"); }
        }

        /// <summary>
        /// A plan becomes active (AllyPower's mode switch, on a pool thread): <see cref="Follow"/> and the CPU / GPU balance
        /// (<see cref="WindowsPower.Follow"/>), then activating it, all under the lock <see cref="Set"/> takes. A game preset sets boost on its own worker, so without the lock boost
        /// turned off there could land on the plan just left while the new one became active with boost on. The screen
        /// keeps its brightness, whatever the plan has (<see cref="PlanBrightness"/>).
        /// </summary>
        public static void FollowAndActivate(Guid plan) => PlanBrightness.Keep(plan, () =>
        {
            lock (Gate)
            {
                Follow(plan);
                WindowsPower.Follow(plan);
                uint r = PowerSetActiveScheme(IntPtr.Zero, ref plan);
                if (r != 0) DebugLogger.Log($"[Power] activating plan {plan} failed ({r})");
            }
        });

        /// <summary>Control left Scarlett: put every plan's boost back the way it was and forget the choice.</summary>
        public static void Release()
        {
            try
            {
                lock (Gate)
                {
                    _lent = false;
                    if (!Plans.Release()) return;
                }
                ReapplySoon();
                DebugLogger.Log("[Boost] handed back: plans' own boost values restored");
            }
            catch (Exception ex) { DebugLogger.Log($"[Boost] restoring the plans failed: {ex.Message}"); }
        }

        /// <summary>A launch has boost now: under <see cref="Gate"/>.</summary>
        private static bool _lent;

        /// <summary>
        /// Boost on for as long as a game starts, whatever the player chose, and back again (<see cref="QuickLaunch"/>).
        /// <see cref="Get"/> still says their choice, <see cref="Set"/> changes it meanwhile, and a plan that becomes active
        /// meanwhile gets boost too. Any thread; writes the power plans.
        /// </summary>
        internal static void LendToLaunch(bool on)
        {
            try
            {
                lock (Gate)
                {
                    if (_lent == on) return;
                    _lent = on;
                    if (!(on ? ActivePlan() is Guid plan && Plans.Lend(plan) : Plans.TakeBack())) return;
                }
                ReapplySoon();
                DebugLogger.Log(on ? "[Boost] on for the launch" : "[Boost] the launch's boost is taken back");
            }
            catch (Exception ex) { DebugLogger.Log($"[Boost] {(on ? "boost for the launch" : "taking the launch's boost back")} failed: {ex.Message}"); }
        }

        /// <summary>
        /// Scarlett starts: a launch's boost still in the power plans is from a Scarlett that ended in the middle of one.
        /// Taken back before anything reads the plans, on both update channels: otherwise boost would stay on, and the next
        /// game preset would take it for the player's own setting.
        /// </summary>
        internal static void TakeBackAfterCrash()
        {
            if (SettingsStore.Data.CpuBoostLaunch.Count == 0) return;
            try
            {
                lock (Gate) Plans.TakeBack();
                ReapplySoon();
                DebugLogger.Log("[Boost] Scarlett ended during a launch last time: the power plans' boost is put back");
            }
            catch (Exception ex) { DebugLogger.Log($"[Boost] putting the plans back failed: {ex.Message}"); }
        }

        /// <summary>What to write and to remember: under <see cref="Gate"/>.</summary>
        private static CpuBoostPlans Plans => new(SettingsStore.Data, Read, Write, SettingsStore.Save);

        private static (uint Ac, uint Dc)? Read(Guid plan)
        {
            uint ac, dc;
            if (PowerReadACValueIndex(IntPtr.Zero, ref plan, ref _subgroup, ref _setting, out ac) != 0) return null;
            if (PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref _subgroup, ref _setting, out dc) != 0) return null;
            return (ac, dc);
        }

        private static void Write(Guid plan, uint ac, uint dc)
        {
            uint a = PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref _subgroup, ref _setting, ac);
            uint b = PowerWriteDCValueIndex(IntPtr.Zero, ref plan, ref _subgroup, ref _setting, dc);
            DebugLogger.Log(a == 0 && b == 0
                ? $"[Boost] plan {plan}: plugged in {ac}, on battery {dc}"
                : $"[Boost] writing plan {plan} failed ({a}, {b})");
        }

        /// <summary>
        /// Windows applies a plan's changed values when the plan is made active again: the active one, a moment later, on a
        /// pool thread, as keeping the brightness through it reads the display (<see cref="PlanBrightness"/>) and
        /// <see cref="Set"/> can be the UI thread's. A plan switched to meanwhile is left alone: it became active with its
        /// boost written (<see cref="FollowAndActivate"/>). <see cref="WindowsPower"/>'s EPP takes the same way: a power
        /// mode's values are applied with the plan too, and the mode stays as it is.
        /// </summary>
        internal static void ReapplySoon() => Task.Run(() =>
        {
            try
            {
                if (ActivePlan() is not Guid plan) return;
                PlanBrightness.Keep(plan, () =>
                {
                    lock (Gate)
                    {
                        if (ActivePlan() != plan) return;
                        uint r = PowerSetActiveScheme(IntPtr.Zero, ref plan);
                        if (r != 0) DebugLogger.Log($"[Boost] re-activating plan {plan} failed ({r})");
                    }
                });
            }
            catch (Exception ex) { DebugLogger.Log($"[Boost] re-activating the plan failed: {ex.Message}"); }
        });

        private static Guid? ActivePlan()
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0) return null;
            try { return Marshal.PtrToStructure<Guid>(ptr); }
            finally { LocalFree(ptr); }
        }

        [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid guid);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
    }
}
