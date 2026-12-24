using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// What <see cref="WindowsPower"/> writes as EPP to Windows' power modes and plans, and what it remembers, with no Windows
    /// calls behind it. A processor with two kinds of core has an EPP for each, by efficiency class (the highest is the
    /// fastest): one choice goes to all of them, as the slower ones alone would leave the cores games lean on as they were
    /// (measured on a Ryzen Z2 Extreme, 3 fast and 5 compact cores: each kind follows its own EPP only). <c>before</c> is
    /// ScarlettSettingsData.EppBefore, the values Scarlett found and replaced; <c>chosen</c> is EppChosen, the player's
    /// choices. The caller holds its lock and saves afterwards.
    /// </summary>
    internal sealed class EppSchemes
    {
        private readonly IDictionary<string, int> _before, _chosen;
        private readonly IReadOnlyList<int> _classes;
        private readonly Func<Guid, bool, int, int?> _read, _readDefault;
        private readonly Func<Guid, bool, int, int, bool> _write;

        /// <param name="classes">The efficiency classes the processor has (<see cref="ProcessorClasses"/>).</param>
        /// <param name="read">A scheme's EPP: scheme, plugged in, class.</param>
        /// <param name="readDefault">The same for the device's default; only asked where <see cref="WindowsPowerRules.HasDefaults"/>.</param>
        /// <param name="write">The same with the value to write; whether Windows took it.</param>
        public EppSchemes(IDictionary<string, int> before, IDictionary<string, int> chosen, IReadOnlyList<int> classes,
            Func<Guid, bool, int, int?> read, Func<Guid, bool, int, int?> readDefault, Func<Guid, bool, int, int, bool> write)
        {
            _before = before;
            _chosen = chosen;
            _classes = classes;
            _read = read;
            _readDefault = readDefault;
            _write = write;
        }

        /// <summary>The EPP to show for a scheme: the fastest cores', as Windows' own modes may give each kind another.</summary>
        public int? Shown(Guid scheme, bool plugged) => _read(scheme, plugged, _classes.Max());

        /// <summary>
        /// The player's choice, for every kind of core. A power mode keeps its own; one made where a power plan's EPP counts
        /// goes along to the next plan (<see cref="Follow"/>). False when Windows didn't take all of it.
        /// </summary>
        public bool Set(Guid scheme, bool plugged, int epp)
        {
            _chosen[ChoiceKey(scheme, plugged)] = epp;
            bool all = true;
            foreach (int cores in _classes) all &= Write(scheme, plugged, cores, epp);
            return all;
        }

        /// <summary>A plan is about to become active: it gets the EPP the player chose in an earlier one. True when there was one to give it.</summary>
        public bool Follow(Guid plan)
        {
            bool any = false;
            foreach (bool plugged in new[] { false, true })
            {
                if (!_chosen.TryGetValue(ChoiceKey(plan, plugged), out int epp)) continue;
                Set(plan, plugged, epp);
                any = true;
            }
            return any;
        }

        /// <summary>
        /// What other software left behind goes, on both power sources: each scheme gets the player's choice, or without one
        /// the device's default. A scheme whose default isn't known stays as it is. What was there is kept as the value from
        /// before Scarlett, as it may have been set on purpose. Says whether anything was written, and whether Windows took
        /// all of it.
        /// </summary>
        public (bool Any, bool All) Settle(IEnumerable<Guid> schemes)
        {
            bool any = false, all = true;
            foreach (var scheme in schemes)
                foreach (bool plugged in new[] { false, true })
                {
                    int? choice = _chosen.TryGetValue(ChoiceKey(scheme, plugged), out int chosen) ? chosen : null;
                    foreach (int cores in _classes)
                    {
                        if (_read(scheme, plugged, cores) is not int now || (choice ?? Default(scheme, plugged, cores)) is not int epp || now == epp) continue;
                        any = true;
                        // In place of one kept from an earlier time: this is what the software before Scarlett left now.
                        if (Write(scheme, plugged, cores, epp)) _before[WindowsPowerRules.Key(scheme, plugged, cores)] = now;
                        else all = false;
                    }
                }
            return (any, all);
        }

        /// <summary>Whether a scheme's EPP isn't what <see cref="Reset"/> would make it, whoever changed it.</summary>
        public bool Differs(Guid scheme, bool plugged) =>
            _classes.Any(cores => _read(scheme, plugged, cores) is int now && Original(scheme, plugged, cores) is int epp && now != epp);

        /// <summary>
        /// A scheme back to the device's default, or where that isn't known (Armoury Crate's plans) to what it had before
        /// Scarlett, and the choice forgotten. With a power plan, so do the others the choice went along to. False when
        /// Windows turned one down: that is kept, to try again.
        /// </summary>
        public bool Reset(Guid scheme, bool plugged)
        {
            _chosen.Remove(ChoiceKey(scheme, plugged));
            bool all = true;
            foreach (int cores in _classes) all &= PutBack(scheme, plugged, cores);
            if (WindowsPowerRules.HasOwnEpp(scheme)) return all;
            foreach (string key in _before.Keys.ToList())
                if (WindowsPowerRules.SchemeOf(key, plugged) is { } of && !WindowsPowerRules.HasOwnEpp(of.Scheme)) all &= PutBack(of.Scheme, plugged, of.Cores);
            return all;
        }

        private bool PutBack(Guid scheme, bool plugged, int cores)
        {
            // A power plan removed since can't be read: only forget it.
            if (_read(scheme, plugged, cores) is int now && Original(scheme, plugged, cores) is int epp && now != epp
                && !_write(scheme, plugged, cores, epp)) return false;
            _before.Remove(WindowsPowerRules.Key(scheme, plugged, cores));
            return true;
        }

        private bool Write(Guid scheme, bool plugged, int cores, int epp)
        {
            if (_read(scheme, plugged, cores) is not int old) return false;
            if (old == epp) return true;
            if (!_write(scheme, plugged, cores, epp)) return false;
            WindowsPowerRules.Remember(_before, WindowsPowerRules.Key(scheme, plugged, cores), old, epp);
            return _read(scheme, plugged, cores) == epp;
        }

        private int? Default(Guid scheme, bool plugged, int cores) => WindowsPowerRules.HasDefaults(scheme) ? _readDefault(scheme, plugged, cores) : null;

        private int? Original(Guid scheme, bool plugged, int cores) =>
            Default(scheme, plugged, cores) ?? (_before.TryGetValue(WindowsPowerRules.Key(scheme, plugged, cores), out int epp) ? epp : null);

        /// <summary>One choice for each power mode with an EPP of its own, and one for all power plans.</summary>
        private static string ChoiceKey(Guid scheme, bool plugged) =>
            WindowsPowerRules.HasOwnEpp(scheme) ? WindowsPowerRules.Key(scheme, plugged) : WindowsPowerRules.SourceKey(plugged);
    }
}
