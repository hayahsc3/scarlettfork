using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// What CPU boost writes to Windows' power plans, and what it remembers of each to put back, with no Windows calls
    /// behind it: <see cref="CpuBoost"/> reads, writes and saves. <c>before</c> is ScarlettSettingsData.CpuBoostBefore: each
    /// changed plan's own values (BoostIndex.Encode) by plan id. The caller holds its lock and saves afterwards.
    /// </summary>
    internal sealed class BoostPlans
    {
        private readonly Dictionary<string, string> _before;
        private readonly Func<Guid, (uint Ac, uint Dc)?> _read;
        private readonly Action<Guid, uint, uint> _write;

        public BoostPlans(Dictionary<string, string> before, Func<Guid, (uint Ac, uint Dc)?> read, Action<Guid, uint, uint> write)
        {
            _before = before;
            _read = read;
            _write = write;
        }

        /// <summary>Boost turned on by the user with <paramref name="plan"/> active: every plan's own values back, and boost on in this one whatever it had.</summary>
        public void TurnOn(Guid plan)
        {
            var before = _before.TryGetValue(Key(plan), out var text) ? BoostIndex.Decode(text) : null;
            PutBack(asked: true);
            // A plan Scarlett never changed, with boost off in Windows already: on means on.
            if (before == null && _read(plan) is { } now && (!BoostIndex.IsOn(now.Ac) || !BoostIndex.IsOn(now.Dc)))
            {
                var (ac, dc) = BoostIndex.Restored(now);
                _write(plan, ac, dc);
            }
        }

        /// <summary>Remember a plan's values (the first time only), then write boost off for both power sources.</summary>
        public void HoldOff(Guid plan)
        {
            if (!_before.ContainsKey(Key(plan)) && _read(plan) is { } v)
                _before[Key(plan)] = BoostIndex.Encode(v.Ac, v.Dc);
            _write(plan, BoostIndex.Disabled, BoostIndex.Disabled);
        }

        /// <summary>
        /// Write back each remembered plan's values. <paramref name="asked"/>: the user turned boost on, so a plan that
        /// had it off before gets it on (Aggressive); otherwise exactly what was there.
        /// </summary>
        public void PutBack(bool asked)
        {
            foreach (var (key, text) in _before.ToList())
            {
                var saved = BoostIndex.Decode(text);
                if (Guid.TryParse(key, out var plan))
                {
                    var (ac, dc) = asked ? BoostIndex.Restored(saved) : saved ?? BoostIndex.Restored(null);
                    // A plan removed since (Armoury Crate reinstalled) can't be written: forget it all the same.
                    _write(plan, ac, dc);
                }
                _before.Remove(key);
            }
        }

        private static string Key(Guid plan) => plan.ToString("D");
    }
}
