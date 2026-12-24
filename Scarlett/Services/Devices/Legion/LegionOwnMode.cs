using Scarlett.Services.Power;
using System;
using System.Threading;

// Pure: the helper, the clock, the wait and the log are handed in, so the tests can drive every step (Scarlett.Tests/LegionOwnModeTests.cs).
namespace Scarlett.Services.Devices
{
    /// <summary>What became of a level put in Lenovo's own mode.</summary>
    /// <param name="Mode">The mode read back; null for no answer.</param>
    /// <param name="Sent">The mode was sent, not only found in place.</param>
    /// <param name="Was">The mode found first; null for no answer.</param>
    internal readonly record struct OwnModeResult(uint? Mode, bool Sent, uint? Was);

    /// <summary>
    /// Runs a power level in Lenovo's own mode (<see cref="LegionBoost.OwnMode"/>) and keeps two things right that the mode
    /// alone doesn't show. The helper has to know the boost it takes off should Scarlett end, so the mode is sent whenever
    /// this level didn't put it there itself, and to every new helper. And after a wake the firmware may name the mode
    /// without its limits (a Go 2's Custom mode did, after a hibernate, until it was left and entered again), so the mode is
    /// left for another of Lenovo's and entered again. Used on the firmware queue; the notes about a wake, a new helper and
    /// a mode event come from any thread.
    /// </summary>
    internal sealed class LegionOwnMode
    {
        private readonly Func<string, string?> _call;
        private readonly Action<int> _wait;
        private readonly Func<DateTime> _now;
        private readonly Action<string> _log;
        private int _woke, _newHelper;
        private readonly object _gate = new();
        private uint? _passing;
        private DateTime _passingAt;

        internal LegionOwnMode(Func<string, string?> call, Action<int> wait, Func<DateTime> now, Action<string> log)
        {
            _call = call;
            _wait = wait;
            _now = now;
            _log = log;
        }

        /// <summary>Lenovo's mode a level runs in now, put there by <see cref="Run"/>; null in Custom mode, or when a level didn't put it there. Set by the caller.</summary>
        internal uint? Level { get; set; }

        /// <summary>The device woke: the mode is left and entered again at the next <see cref="Run"/>.</summary>
        internal void Woke() => Volatile.Write(ref _woke, 1);

        /// <summary>The helper may be a new one, which knows of no boost: the next limit that boosts is sent to it.</summary>
        internal void NewHelper() => Volatile.Write(ref _newHelper, 1);

        /// <summary>True once after <see cref="NewHelper"/>, for a boost that is written in Custom mode.</summary>
        internal bool TakeNewHelper() => Interlocked.Exchange(ref _newHelper, 0) == 1;

        /// <summary>The event for <paramref name="mode"/> is the echo of the mode passed through after a wake, not a change made elsewhere.</summary>
        internal bool IsPassing(uint? mode)
        {
            var now = _now();
            lock (_gate) return mode != null && _passing == mode && now - _passingAt <= LegionLimitRecovery.OwnModeWindow;
        }

        /// <summary>
        /// Put Lenovo's <paramref name="mode"/> in force for a level of these limits. Only a mode this level put there itself,
        /// with the same helper and no sleep since, is left as it is.
        /// </summary>
        internal OwnModeResult Run(uint mode, BoostLimits limits)
        {
            var (was, before) = Read();
            // The connection is made by the read above, so a new helper is already known here.
            if (was == null) return new(null, false, null);
            bool woke = Interlocked.Exchange(ref _woke, 0) == 1, newHelper = TakeNewHelper();
            if (was == mode && Level == mode && !woke && !newHelper) return new(mode, false, was);

            string name = LegionPowerLevelRules.ModeName(mode);
            if (was == mode && woke)
            {
                // Never above Lenovo's own limits, and for half a second only.
                uint via = mode == LenovoFirmware.ModeQuiet ? LenovoFirmware.ModeBalanced : LenovoFirmware.ModeQuiet;
                lock (_gate) (_passing, _passingAt) = (via, _now());
                _log($"after sleep: leaving {name} mode for {LegionPowerLevelRules.ModeName(via)} and entering it again");
                Send(via, limits.Steady);
                _wait(LegionLimitRecovery.ModeMs);
            }
            uint? now = Send(mode, limits.Steady);
            string after = now == mode ? Read().Limits : "?";
            _log($"{limits} W is Lenovo's own {name} mode: mode was {was} ({before} W), reads {now?.ToString() ?? "no answer"} ({after} W)");
            if (now != mode)
            {
                // The next try has to do the same again.
                if (woke) Woke();
                if (newHelper) NewHelper();
            }
            return new(now, true, was);
        }

        /// <summary>The mode and the limits as the firmware gives them. What it gives for the limits in Lenovo's own modes isn't known yet: for the log only.</summary>
        private (uint? Mode, string Limits) Read()
        {
            string? answer = _call("state");
            if (!LegionHelperProtocol.IsOk(answer)) return (null, "?");
            var values = LegionHelperProtocol.Values(answer);
            string One(string key) => LegionHelperProtocol.Number(values, key)?.ToString() ?? "?";
            return (LegionHelperProtocol.Number(values, "mode"), $"{One("spl")}/{One("sppt")}/{One("fppt")}");
        }

        /// <summary>One mode with the watts the helper goes level at; the mode read back, or null for no answer or a refusal.</summary>
        private uint? Send(uint mode, int watts)
        {
            string? answer = _call($"mode {mode} {watts}");
            return LegionHelperProtocol.IsOk(answer) ? LegionHelperProtocol.Number(LegionHelperProtocol.Values(answer), "now") : null;
        }
    }
}
