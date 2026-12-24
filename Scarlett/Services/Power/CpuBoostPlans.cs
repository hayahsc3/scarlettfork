using Scarlett.Models;
using System;
using System.Collections.Generic;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// CPU boost's whole behaviour over the power plans and the settings, with no Windows calls behind it: the player's
    /// choice (<see cref="BoostPlans"/>), and boost lent to a launch on top of it (<see cref="LaunchBoostPlans"/>).
    /// <see cref="CpuBoost"/> holds its lock around each call and makes a changed plan active again afterwards.
    /// </summary>
    internal sealed class CpuBoostPlans
    {
        private readonly ScarlettSettingsData _d;
        private readonly Func<Guid, (uint Ac, uint Dc)?> _read;
        private readonly Action<Guid, uint, uint> _write;
        private readonly Action _save;

        /// <param name="save">Writes the settings to disk before it returns.</param>
        public CpuBoostPlans(ScarlettSettingsData d, Func<Guid, (uint Ac, uint Dc)?> read, Action<Guid, uint, uint> write, Action save)
        {
            _d = d;
            _read = read;
            _write = write;
            _save = save;
        }

        /// <summary>A plan's values as the player has them: during a launch, without what it was lent. Needs no lock.</summary>
        public (uint Ac, uint Dc)? Chosen(Guid plan) => LaunchBoostPlans.Without(_d.CpuBoostLaunch, plan) ?? _read(plan);

        /// <summary>The player, or a game preset, turns boost on or off with <paramref name="plan"/> active.</summary>
        /// <param name="lent">A launch has boost now: it keeps it, over the new choice.</param>
        public void Choose(Guid plan, bool on, bool lent)
        {
            // What a launch was lent comes off first, so the choice is written over what the plans really had.
            Launch.PutBack(_d.CpuBoostOff);
            Launch.Forget(plan);
            _d.CpuBoostOff = !on;
            if (on) Plans.TurnOn(plan);
            else Plans.HoldOff(plan);
            _save();
            if (lent) Lend(plan);
        }

        /// <summary>A plan is about to become active: boost off in it too while the player has it off, on for a launch.</summary>
        public void Follow(Guid plan, bool lent)
        {
            Launch.PutBack(_d.CpuBoostOff); // the plan left behind gets its own values back
            if (_d.CpuBoostOff)
            {
                Plans.HoldOff(plan);
                _save();
            }
            if (lent) Lend(plan);
        }

        /// <summary>Boost on in this plan for a launch. True when that changed it.</summary>
        public bool Lend(Guid plan) =>
            Launch.Lift(plan, _d.CpuBoostBefore.TryGetValue(plan.ToString("D"), out var own) ? BoostIndex.Decode(own) : null);

        /// <summary>The launch is over, or a Scarlett that ended during one left its boost behind. True when a plan was changed.</summary>
        public bool TakeBack() => Launch.PutBack(_d.CpuBoostOff);

        /// <summary>Control left Scarlett: every plan's own boost, and no choice kept. True when a plan was changed.</summary>
        public bool Release()
        {
            bool lent = TakeBack();
            if (!_d.CpuBoostOff && _d.CpuBoostBefore.Count == 0) return lent;
            _d.CpuBoostOff = false;
            Plans.PutBack(asked: false);
            _save();
            return true;
        }

        private BoostPlans Plans => new(_d.CpuBoostBefore, _read, _write);

        private LaunchBoostPlans Launch => new(_d.CpuBoostLaunch, _read, _write, kept =>
        {
            _d.CpuBoostLaunch = kept;
            _save();
        });
    }
}
