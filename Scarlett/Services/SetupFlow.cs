using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// The order of first-run setup's pages (OnboardingPage). Free of WinUI so it can be tested on its own.
    /// </summary>
    internal static class SetupFlow
    {
        internal enum Step
        {
            Device, DeviceControl, Buttons, LivingRoom, Colors, HoldShortcuts, QuickResume, EnhancedSleep, Hibernate, SleepAnimation,
            Home, Theme, Pages, SettingsLayout, AchievementPopups, QuickAccess, Updates, SteamGridDb, Accounts, EmulatedGames, Community,
        }

        /// <summary>
        /// What decides which pages setup has. A page that depends on an answer not given yet (or a search still
        /// running) is counted as coming, so the page count only ever shrinks as setup goes on.
        /// </summary>
        /// <param name="Buttons">Armoury Crate keeps performance control on an Ally, so who controls the buttons is a choice.</param>
        /// <param name="QuickAccess">The device has buttons that can open Game Bar, so Quick access can take its place.</param>
        internal readonly record struct Facts(
            bool LivingRoom, bool DeviceControl, bool HoldShortcuts, bool EnhancedSleep, bool Hibernate, bool SleepAnimation, bool EmulatedGames,
            bool QuickAccess = false, bool Buttons = false);

        /// <summary>
        /// Whether setup asks who controls the buttons (<see cref="Step.Buttons"/>): on an Ally whose controller Scarlett
        /// writes (<paramref name="writesChip"/>), when Armoury Crate has performance control and isn't switched off
        /// (<paramref name="makerInControl"/>). Until the Device control page is answered it counts as coming wherever
        /// Armoury Crate is, or may be: the first look for it (<paramref name="looked"/>) can end after setup has opened.
        /// </summary>
        internal static bool AsksButtons(bool writesChip, bool looked, bool makerHere, bool controlAnswered, bool makerInControl) =>
            writesChip && (controlAnswered ? makerHere && makerInControl : makerHere || !looked);

        /// <summary>
        /// Every page in order. <paramref name="keep"/> (the page on screen) stays in even if its condition stopped
        /// holding while it showed, so it doesn't lose its place.
        /// </summary>
        internal static List<Step> Order(Facts facts, Step? keep = null)
        {
            var steps = new List<Step> { Step.Device };
            void Add(Step step, bool wanted)
            {
                if (wanted || step == keep) steps.Add(step);
            }
            Add(Step.LivingRoom, facts.LivingRoom);
            Add(Step.DeviceControl, !facts.LivingRoom && facts.DeviceControl);
            // Who controls the buttons: right after the choice it hangs on, when that left Armoury Crate in control.
            Add(Step.Buttons, !facts.LivingRoom && facts.Buttons);
            // Colors: every device, right after the pages about the device itself (which decide the rest) and before the
            // other choices, so every page after it already shows the colors chosen.
            steps.Add(Step.Colors);
            Add(Step.HoldShortcuts, facts.HoldShortcuts);
            steps.Add(Step.QuickResume);
            Add(Step.EnhancedSleep, facts.EnhancedSleep);
            Add(Step.Hibernate, facts.EnhancedSleep && facts.Hibernate);
            Add(Step.SleepAnimation, facts.EnhancedSleep && facts.SleepAnimation);
            // Settings layout: every device, after the other choices about how Scarlett looks. Achievement pop-ups: every
            // device, after it. Quick access in place of Game Bar: after that, the other choice about what shows over a
            // game, on a handheld with buttons that open Game Bar.
            steps.AddRange(new[] { Step.Home, Step.Theme, Step.Pages, Step.SettingsLayout, Step.AchievementPopups });
            Add(Step.QuickAccess, !facts.LivingRoom && facts.QuickAccess);
            steps.AddRange(new[] { Step.Updates, Step.SteamGridDb, Step.Accounts });
            Add(Step.EmulatedGames, facts.EmulatedGames);
            steps.Add(Step.Community);
            return steps;
        }

        /// <summary>
        /// The pages left from <paramref name="current"/> to the end, <paramref name="current"/> included, on the longest
        /// of <paramref name="ways"/>: on the Device page both a handheld's and a living-room PC's, as neither is chosen yet.
        /// </summary>
        internal static int Remaining(Step current, params Facts[] ways)
        {
            int most = 0;
            foreach (var facts in ways)
            {
                var order = Order(facts, current);
                most = System.Math.Max(most, order.Count - order.IndexOf(current));
            }
            return most;
        }
    }
}
