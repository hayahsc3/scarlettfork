using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// CPU boost lent to a launch (<see cref="QuickLaunch"/>): on in the power plan for as long as the game starts, whatever
    /// the player's choice, with no Windows calls behind it. <c>kept</c> is what each changed plan had
    /// (ScarlettSettingsData.CpuBoostLaunch, BoostIndex.Encode by plan id), and it is on disk before the plan is written:
    /// if Scarlett ends in the middle, the next start finds it and puts the plans back. It is kept apart from what
    /// <see cref="BoostPlans"/> remembers, so the player's own choice is never touched or mistaken for the launch's.
    /// The caller (<see cref="CpuBoostPlans"/>) is under CpuBoost's lock.
    /// </summary>
    internal sealed class LaunchBoostPlans
    {
        private readonly Dictionary<string, string> _kept;
        private readonly Func<Guid, (uint Ac, uint Dc)?> _read;
        private readonly Action<Guid, uint, uint> _write;
        private readonly Action<Dictionary<string, string>> _save;

        /// <param name="kept">What the settings have now. Not changed: each change is a new one handed to <paramref name="save"/>, so it can be read without the lock.</param>
        /// <param name="save">Puts it in the settings and writes them to disk before it returns.</param>
        public LaunchBoostPlans(IReadOnlyDictionary<string, string> kept, Func<Guid, (uint Ac, uint Dc)?> read,
            Action<Guid, uint, uint> write, Action<Dictionary<string, string>> save)
        {
            _kept = new(kept);
            _read = read;
            _write = write;
            _save = save;
        }

        /// <summary>A plan's values without the launch, or null when the launch hasn't changed it: what the player is shown, and what a game preset takes for the normal setting.</summary>
        public static (uint Ac, uint Dc)? Without(IReadOnlyDictionary<string, string> kept, Guid plan) =>
            kept.TryGetValue(Key(plan), out var text) ? BoostIndex.Decode(text) : null;

        /// <summary>Boost on in this plan. True when it was changed; false when it boosts already, or can't be read.</summary>
        /// <param name="own">The plan's own values where Scarlett holds its boost off, so it gets those and not a guess.</param>
        public bool Lift(Guid plan, (uint Ac, uint Dc)? own)
        {
            if (_read(plan) is not { } now || (BoostIndex.IsOn(now.Ac) && BoostIndex.IsOn(now.Dc))) return false;
            if (!_kept.ContainsKey(Key(plan)))
            {
                _kept[Key(plan)] = BoostIndex.Encode(now.Ac, now.Dc);
                _save(new(_kept));
            }
            var (ac, dc) = BoostIndex.Restored(own ?? now);
            _write(plan, ac, dc);
            return true;
        }

        /// <summary>
        /// Every changed plan as it was. A plan Windows didn't take the values for stays remembered, for the next time;
        /// one that is gone (Armoury Crate reinstalled) is forgotten. True when a plan was changed back.
        /// </summary>
        /// <param name="off">The player's choice is boost off: what a damaged entry is taken for. Without it such a plan stays as it is.</param>
        public bool PutBack(bool off)
        {
            if (_kept.Count == 0) return false;
            bool changed = false;
            foreach (var (key, text) in _kept.ToList())
            {
                (uint Ac, uint Dc)? was = BoostIndex.Decode(text);
                if (was == null && off) was = (BoostIndex.Disabled, BoostIndex.Disabled);
                if (was is { } v && Guid.TryParse(key, out var plan) && _read(plan) != null)
                {
                    _write(plan, v.Ac, v.Dc);
                    changed = true;
                    if (_read(plan) != v) continue;
                }
                _kept.Remove(key);
            }
            _save(new(_kept));
            return changed;
        }

        /// <summary>The player (or a game preset) just chose for this plan: what it had before the launch is no longer wanted.</summary>
        public void Forget(Guid plan)
        {
            if (_kept.Remove(Key(plan))) _save(new(_kept));
        }

        private static string Key(Guid plan) => plan.ToString("D");
    }
}
