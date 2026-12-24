using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// What <see cref="WindowsPower"/> decides without Windows: the power modes of Windows Settings → Power, where a mode's
    /// energy performance preference (EPP) is kept, its steps, and which values are remembered to be put back.
    /// </summary>
    internal static class WindowsPowerRules
    {
        public const string Efficiency = "efficiency", Balanced = "balanced", Performance = "performance";

        /// <summary>A mode that isn't one of <see cref="Modes"/> (the maker's, or Windows 10's Better performance): shown as none, and another can be chosen.</summary>
        public const string Other = "other";

        /// <summary>Whether the player has the power mode and the balance at all: a device Scarlett has power control for, and their channel (<see cref="ExperimentalFeature.WindowsPower"/>).</summary>
        public static bool Offered(bool powerControl, UpdateChannel channel) => powerControl && ExperimentalFeatures.IsOn(ExperimentalFeature.WindowsPower, channel);

        /// <summary>The modes from saving to speed: the id commands use, Windows' GUID for it, and the keys of its name and short name.</summary>
        public static readonly (string Id, Guid Mode, string Key, string ShortKey)[] Modes =
        {
            (Efficiency, new("961cc777-2547-4f9d-8174-7d86181b8a7a"), "WindowsPowerModeEfficiency", "WindowsPowerModeEfficiencyShort"),
            (Balanced, Guid.Empty, "WindowsPowerModeBalanced", "WindowsPowerModeBalanced"),
            (Performance, new("ded574b5-45a0-4f42-8737-46345c09c238"), "WindowsPowerModePerformance", "WindowsPowerModePerformanceShort"),
        };

        /// <summary>The mode's index in <see cref="Modes"/>, or -1 for none of them (no id, or one Scarlett doesn't know).</summary>
        public static int IndexOf(string? id) => Array.FindIndex(Modes, m => m.Id == id);

        /// <summary>The id of one of Windows' mode GUIDs, or <see cref="Other"/> for a mode Scarlett doesn't know.</summary>
        public static string IdOf(Guid mode) => Modes.FirstOrDefault(m => m.Mode == mode).Id ?? Other;

        /// <summary>
        /// Where the EPP in force under <paramref name="mode"/> is kept. Best power efficiency and Best performance have an
        /// EPP of their own, which Windows uses over the power plan's; Balanced has none, so there it is the plan's. Written
        /// to the plan alone, EPP would do nothing in the other two (measured on a Legion Go 2, 83N0, Windows 11 26300: plan
        /// at 40, 10 in force under Best performance and 50 under Best power efficiency). A plan that takes no modes
        /// (<see cref="TakesModes"/>) always counts itself, and so it does under a mode Windows 11 no longer has values for
        /// (Better performance: the plan's was in force).
        /// </summary>
        public static Guid EppScheme(Guid mode, Guid plan, bool takesModes) => takesModes && HasOwnEpp(mode) ? mode : plan;

        /// <summary>Whether a scheme is a power mode with an EPP of its own, and not a power plan.</summary>
        public static bool HasOwnEpp(Guid scheme) => IdOf(scheme) is Efficiency or Performance;

        /// <summary>Windows' Balanced power plan, whose EPP is the Balanced mode's.</summary>
        public static readonly Guid BalancedPlan = new("381b4222-f694-41f0-9685-ff5bb260df2e");

        private static readonly Guid HighPerformancePlan = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"), PowerSaverPlan = new("a1841308-3541-4fab-bc81-f71556f20b4a");

        /// <summary>
        /// Whether Windows knows the device's default EPP for a scheme: its own modes and plans. For another plan it answers
        /// with the default of the one it is made from, which needn't be what its maker gave it (Armoury Crate's Silent).
        /// </summary>
        public static bool HasDefaults(Guid scheme) => HasOwnEpp(scheme) || scheme == BalancedPlan || scheme == HighPerformancePlan || scheme == PowerSaverPlan;

        /// <summary>The schemes to settle as Scarlett takes control: the three modes', and the plan in use when it is another of Windows' own.</summary>
        public static IReadOnlyList<Guid> ToSettle(Guid? plan) => Modes.Select(m => HasOwnEpp(m.Mode) ? m.Mode : BalancedPlan)
            .Concat(plan is Guid active && HasDefaults(active) ? new[] { active } : Array.Empty<Guid>()).Distinct().ToList();

        /// <summary>
        /// Whether a switch of performance control settles the balances (<see cref="WindowsPower.Settle"/>): only one that
        /// gives Scarlett the control it didn't have. The same switch also renews Scarlett's helper, which the update screen
        /// offers, and switches off software that came back: the player's balances stay as they are then.
        /// </summary>
        public static bool Settles(bool hadControl, bool getsControl) => getsControl && !hadControl;

        /// <summary>
        /// Whether Windows uses its power modes with a power plan, by the plan's type ("Power plan type": 0 power saver,
        /// 1 high performance, 2 balanced): only with a balanced one. With another, Windows takes a mode and says it is
        /// chosen, and uses the plan's values all the same (measured as above). Yes when the type can't be read.
        /// </summary>
        public static bool TakesModes(int? planType) => planType is null or 2;

        /// <summary>What decides in place of the player's choice: Energy saver (power mode and balance), or a power plan that takes no modes (the mode alone).</summary>
        public const string Saver = "saver", OwnPlan = "plan";

        /// <summary>
        /// What decides for a power source (<see cref="Saver"/> or <see cref="OwnPlan"/>), or null when the player does.
        /// Energy saver only for the source in use: it goes off or on with the charger.
        /// </summary>
        public static string? HeldBy(bool energySaver, bool sourceInUse, bool takesModes) => energySaver && sourceInUse ? Saver : takesModes ? null : OwnPlan;

        /// <summary>The key of the line that says why the power mode can't be chosen, or null when it can.</summary>
        public static string? HeldKey(string? heldBy) => heldBy switch { null => null, Saver => "WindowsPowerEnergySaver", _ => "WindowsPowerModeNotInPlan" };

        /// <summary>The key of what stands in the power mode's place meanwhile.</summary>
        public static string HeldShortKey(string heldBy) => heldBy == Saver ? "EnergySaver" : "NotAvailable";

        public const int EppMax = 100, EppStep = 5;

        /// <summary>One step up or down, onto the steps of 5 (from 33: 35 or 30), stopping at 0 and 100.</summary>
        public static int StepEpp(int epp, int dir)
        {
            int next = dir > 0 ? (epp / EppStep + 1) * EppStep : (epp - 1 + EppStep) / EppStep * EppStep - EppStep;
            return dir == 0 ? epp : Math.Clamp(next, 0, EppMax);
        }

        /// <summary>
        /// An EPP shown as the CPU / GPU balance, the processor's side first: "80%/20%" for 20. Processor and graphics share a
        /// handheld's power limit, so a processor that holds back (a high EPP) leaves graphics more of it. A way to say which
        /// side is favoured, not a measured share of the watts.
        /// </summary>
        public static string Split(int epp) => $"{EppMax - epp}%/{epp}%";

        /// <summary>The processor's side of the balance, 0 to 1: the filled part of its bar.</summary>
        public static double CpuShare(int epp) => (EppMax - epp) / (double)EppMax;

        /// <summary>The EPP a step along the balance: right (1) is more for the processor, so a lower EPP.</summary>
        public static int StepBalance(int epp, int dir) => StepEpp(epp, -dir);

        /// <summary>
        /// Whether EPP can be shown as a CPU / GPU balance: one of the adapters is graphics built into the processor. Yes too
        /// when Windows names no hardware adapter at all (null or none): a handheld has them, and its driver may be changing.
        /// </summary>
        public static bool SharesPower(IReadOnlyCollection<(bool Hardware, bool Integrated)>? adapters) =>
            adapters == null || !adapters.Any(a => a.Hardware) || adapters.Any(a => a.Hardware && a.Integrated);

        /// <summary>How a power source is written in settings.</summary>
        public static string SourceKey(bool plugged) => plugged ? "plugged" : "battery";

        /// <summary>The key a scheme's EPP on one power source is remembered under, for one kind of core (its efficiency class, left out for 0).</summary>
        public static string Key(Guid scheme, bool plugged, int cores = 0) => $"{scheme:D}|{SourceKey(plugged)}{(cores == 0 ? "" : $"|{cores}")}";

        /// <summary>A remembered value's scheme and kind of core, when it is one for this power source; null otherwise.</summary>
        public static (Guid Scheme, int Cores)? SchemeOf(string key, bool plugged)
        {
            var parts = key.Split('|');
            int cores = 0;
            return parts.Length is 2 or 3 && parts[1] == SourceKey(plugged) && Guid.TryParse(parts[0], out var scheme)
                && (parts.Length == 2 || (int.TryParse(parts[2], out cores) && cores is > 0 and < ProcessorClasses.Most)) ? (scheme, cores) : null;
        }

        /// <summary>
        /// Keep the value from before Scarlett's first change (<paramref name="old"/>), and forget it once the player is back
        /// on it. True when <paramref name="before"/> changed and is to be saved.
        /// </summary>
        public static bool Remember(IDictionary<string, int> before, string key, int old, int chosen)
        {
            if (before.TryGetValue(key, out int first)) return first == chosen && before.Remove(key);
            if (old == chosen) return false;
            before[key] = old;
            return true;
        }
    }
}
