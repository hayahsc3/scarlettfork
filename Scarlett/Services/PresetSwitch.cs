using Scarlett.Models;
using System;

namespace Scarlett.Services
{
    /// <summary>
    /// What the settings file says about a switch of game presets (ScarlettSettingsData.GamePresetApplied, GamePresetNormal
    /// and GamePresetUnfinished), and how one switch changes it, with no hardware or file behind it: <see cref="Run"/>
    /// saves the state <see cref="Begin"/> gives before the first write to the device, and the one <see cref="Finish"/> gives
    /// after the last. So wherever Scarlett is ended in between, the player's normal settings are still in the file.
    /// Linked into the tests.
    /// </summary>
    internal static class PresetSwitch
    {
        /// <param name="Applied">The game whose preset is in force, or null: the normal settings.</param>
        /// <param name="Normal">The normal settings, kept while a preset is in force or a switch isn't finished; else null.</param>
        /// <param name="Unfinished">The switch to <paramref name="Applied"/> was started and hasn't finished.</param>
        internal readonly record struct State(string? Applied, PresetValues? Normal, bool Unfinished);

        /// <summary>
        /// One switch, in the order that keeps the normal settings safe: the state changed and saved, the device written,
        /// the state changed and saved again. A write that throws leaves the switch unfinished.
        /// </summary>
        /// <param name="live">What the device has, or will have once a change it already took on is done.</param>
        /// <param name="change">Puts the state the function makes of the present one in the settings, under their lock.</param>
        /// <param name="save">Saves the settings.</param>
        /// <param name="write">Writes the target (first) to the device. The second is the normal settings, as they are at the start of the switch.</param>
        public static void Run(string? want, PresetValues? values, PresetChoices? choices, PresetValues live,
            Action<Func<State, State>> change, Action save, Action<PresetValues, PresetValues> write)
        {
            PresetValues target = live, normal = live;
            change(now =>
            {
                (var begun, target) = Begin(now, want, values, choices, live);
                normal = begun.Normal!.Copy(); // the kept ones can be changed while the device is written
                return begun;
            });
            save();
            write(target, normal);
            change(now => Finish(now, want));
            save();
        }

        /// <summary>
        /// A switch to <paramref name="want"/>'s preset (<paramref name="values"/>), or to the normal settings (both null),
        /// with <paramref name="live"/> on the device: the state to save before anything is written, and what the device
        /// should have at the end.
        /// </summary>
        public static (State Next, PresetValues Target) Begin(State now, string? want, PresetValues? values, PresetChoices? choices, PresetValues live)
        {
            var normal = GamePresetRules.Normal(now.Applied, now.Normal, live, now.Unfinished);
            // What the device can't be set to now (a mode the display doesn't list, a fan mode it doesn't have) is the normal one.
            var target = GamePresetRules.Target(values == null ? null : GamePresetEdits.Usable(values, choices!, normal), normal);
            // The normal settings are kept while they are written back too, until they are.
            return (new State(want, normal.Copy(), true), target);
        }

        /// <summary>Everything is written: finished, and, back to normal, the kept normal settings dropped.</summary>
        public static State Finish(State now, string? want) => now with { Unfinished = false, Normal = want == null ? null : now.Normal };

        /// <summary>The normal settings kept while a preset is in force (or a switch didn't finish), as a copy, else null: the device has them.</summary>
        public static PresetValues? Kept(State now) =>
            (now.Applied != null || now.Unfinished) && now.Normal is { } kept ? kept.Copy() : null;
    }
}
