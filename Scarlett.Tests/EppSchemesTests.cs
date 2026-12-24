using System;
using System.Collections.Generic;
using System.Linq;
using Scarlett.Services.Power;
using Xunit;

namespace Scarlett.Tests
{
    public class EppSchemesTests
    {
        private static readonly Guid Silent = new("00000000-0000-0000-0000-0000000000a1"), Turbo = new("00000000-0000-0000-0000-0000000000b2"),
            Mode = new("ded574b5-45a0-4f42-8737-46345c09c238"), Efficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a"), Balanced = WindowsPowerRules.BalancedPlan;

        /// <summary>Windows' side: the values by scheme, source and kind of core, and which it turns down.</summary>
        private sealed class Windows
        {
            public readonly Dictionary<(Guid, bool, int), int> Values = new(), Defaults = new();
            public readonly HashSet<(Guid, bool, int)> Refuses = new();
            public readonly Dictionary<string, int> Before = new(), Chosen = new();
            public int Writes;

            public Windows Has(Guid scheme, params int[] byClass)
            {
                foreach (bool plugged in new[] { false, true })
                    for (int cores = 0; cores < byClass.Length; cores++) Values[(scheme, plugged, cores)] = byClass[cores];
                return this;
            }

            /// <summary>The device's defaults by kind of core, which the values start at.</summary>
            public Windows Defaulting(Guid scheme, int[] plugged, int[] battery)
            {
                for (int cores = 0; cores < plugged.Length; cores++)
                {
                    Values[(scheme, true, cores)] = Defaults[(scheme, true, cores)] = plugged[cores];
                    Values[(scheme, false, cores)] = Defaults[(scheme, false, cores)] = battery[cores];
                }
                return this;
            }

            /// <summary>A Legion Go 2's (83N0): compact cores, then fast ones.</summary>
            public static Windows LegionGo2() => new Windows().Defaulting(Efficiency, new[] { 50, 50 }, new[] { 100, 90 })
                .Defaulting(Balanced, new[] { 20, 20 }, new[] { 90, 60 }).Defaulting(Mode, new[] { 10, 10 }, new[] { 10, 10 });

            public int[] Of(Guid scheme, bool plugged) => Values.Where(v => v.Key.Item1 == scheme && v.Key.Item2 == plugged).OrderBy(v => v.Key.Item3).Select(v => v.Value).ToArray();

            public EppSchemes With(params int[] classes) => new(Before, Chosen, classes,
                (scheme, plugged, cores) => Values.TryGetValue((scheme, plugged, cores), out int v) ? v : null,
                (scheme, plugged, cores) => Defaults.TryGetValue((scheme, plugged, cores), out int v) ? v : null,
                (scheme, plugged, cores, epp) =>
                {
                    if (Refuses.Contains((scheme, plugged, cores)) || !Values.ContainsKey((scheme, plugged, cores))) return false;
                    Values[(scheme, plugged, cores)] = epp;
                    Writes++;
                    return true;
                });
        }

        [Fact]
        public void EveryKindOfCoreGetsTheChoiceAndItsOwnDefaultBack()
        {
            var windows = Windows.LegionGo2();
            var epp = windows.With(0, 1);
            Assert.Equal(90, epp.Shown(Efficiency, plugged: false)); // the fast cores'
            Assert.True(epp.Set(Efficiency, plugged: false, 40));
            Assert.Equal(new[] { 40, 40 }, windows.Of(Efficiency, plugged: false));
            Assert.Equal(new[] { 50, 50 }, windows.Of(Efficiency, plugged: true)); // the other source's stay
            Assert.Equal(new[] { 10, 10 }, windows.Of(Mode, plugged: false)); // and the other modes'
            Assert.True(epp.Differs(Efficiency, plugged: false));
            Assert.False(epp.Differs(Efficiency, plugged: true));
            Assert.True(epp.Reset(Efficiency, plugged: false));
            Assert.Equal(new[] { 100, 90 }, windows.Of(Efficiency, plugged: false));
            Assert.False(epp.Differs(Efficiency, plugged: false));
            Assert.Empty(windows.Before);
            Assert.Empty(windows.Chosen);
        }

        [Fact]
        public void AResetIsTheDevicesDefaultAndNotWhatOtherSoftwareLeft()
        {
            var windows = Windows.LegionGo2().Has(Balanced, 0, 0); // found on a Legion Go 2, before Scarlett ever wrote there
            var epp = windows.With(0, 1);
            Assert.True(epp.Differs(Balanced, plugged: true)); // whoever changed it
            Assert.True(epp.Set(Balanced, plugged: true, 35));
            Assert.True(epp.Reset(Balanced, plugged: true));
            Assert.Equal(new[] { 20, 20 }, windows.Of(Balanced, plugged: true));
            Assert.Equal(new[] { 0, 0 }, windows.Of(Balanced, plugged: false)); // the row reset was the other one
            // One kind of core left elsewhere counts too, though the balance shown is the default.
            windows.Values[(Mode, true, 0)] = 100;
            Assert.Equal(10, epp.Shown(Mode, plugged: true));
            Assert.True(epp.Differs(Mode, plugged: true));
            Assert.True(epp.Reset(Mode, plugged: true));
            Assert.Equal(new[] { 10, 10 }, windows.Of(Mode, plugged: true));
        }

        private static readonly Guid[] AllModes = { Efficiency, Balanced, Mode };

        [Fact]
        public void WhatOtherSoftwareLeftGoesAsScarlettTakesControl()
        {
            var windows = Windows.LegionGo2().Has(Balanced, 0, 0).Has(Silent, 60, 60);
            windows.Values[(Mode, true, 1)] = 100;
            var epp = windows.With(0, 1);
            Assert.Equal((true, true), epp.Settle(AllModes));
            Assert.Equal(windows.Defaults, windows.Values.Where(v => v.Key.Item1 != Silent).ToDictionary(v => v.Key, v => v.Value));
            Assert.Equal(new[] { 60, 60 }, windows.Of(Silent, plugged: true));
            Assert.Equal(5, windows.Writes); // only what was elsewhere
            // What was there is remembered, as it may have been set on purpose.
            var found = new Dictionary<string, int> { [WindowsPowerRules.Key(Mode, plugged: true, 1)] = 100 };
            foreach (bool plugged in new[] { false, true })
                foreach (int cores in new[] { 0, 1 }) found[WindowsPowerRules.Key(Balanced, plugged, cores)] = 0;
            Assert.Equal(found, windows.Before);
            Assert.Empty(windows.Chosen);
            Assert.Equal((false, true), epp.Settle(AllModes));
            Assert.Equal(5, windows.Writes);
            Assert.Equal(found, windows.Before);
        }

        [Fact]
        public void TakingControlAgainRemembersWhatWasThereThisTime()
        {
            var windows = Windows.LegionGo2().Has(Balanced, 0, 0);
            var epp = windows.With(0, 1);
            string slower = WindowsPowerRules.Key(Balanced, plugged: true), faster = WindowsPowerRules.Key(Balanced, plugged: true, 1);
            Assert.Equal((true, true), epp.Settle(AllModes));
            Assert.True(epp.Set(Balanced, plugged: true, 35));
            Assert.Equal(0, windows.Before[faster]); // the first one, not Scarlett's own in between
            windows.Has(Balanced, 70, 65); // the other tool had the device again, set by hand this time
            Assert.Equal((true, true), epp.Settle(AllModes));
            Assert.Equal(new[] { 35, 35 }, windows.Of(Balanced, plugged: true));
            Assert.Equal((70, 65), (windows.Before[slower], windows.Before[faster]));
            // One Windows turns down is still there, so there is nothing to remember in place of the earlier one.
            windows.Has(Balanced, 50, 50);
            windows.Refuses.Add((Balanced, true, 1));
            Assert.Equal((true, false), epp.Settle(AllModes));
            Assert.Equal((50, 65), (windows.Before[slower], windows.Before[faster]));
        }

        [Fact]
        public void AChoiceMadeInScarlettOutlastsOtherSoftware()
        {
            var windows = Windows.LegionGo2();
            var epp = windows.With(0, 1);
            Assert.True(epp.Set(Mode, plugged: true, 45));
            Assert.True(epp.Set(Balanced, plugged: false, 70));
            foreach (var key in windows.Values.Keys.ToList()) windows.Values[key] = 0; // another tool had the device meanwhile
            Assert.Equal((true, true), epp.Settle(AllModes));
            Assert.Equal(new[] { 45, 45 }, windows.Of(Mode, plugged: true));
            Assert.Equal(new[] { 10, 10 }, windows.Of(Mode, plugged: false));
            Assert.Equal(new[] { 70, 70 }, windows.Of(Balanced, plugged: false));
            Assert.Equal(new[] { 20, 20 }, windows.Of(Balanced, plugged: true));
            // Reset: the choice is gone for the next time too.
            Assert.True(epp.Reset(Mode, plugged: true));
            Assert.Equal((false, true), epp.Settle(AllModes));
            Assert.Equal(new[] { 10, 10 }, windows.Of(Mode, plugged: true));
        }

        [Fact]
        public void WithoutAKnownDefaultNothingIsGuessed()
        {
            var windows = new Windows().Has(Mode, 0, 0).Has(Silent, 60, 60);
            windows.Defaults[(Silent, true, 0)] = windows.Defaults[(Silent, true, 1)] = 20; // Windows' answer for a maker's plan: Balanced's
            var epp = windows.With(0, 1);
            Assert.Equal((false, true), epp.Settle(new[] { Mode, Silent }));
            Assert.False(epp.Differs(Mode, plugged: true));
            Assert.False(epp.Differs(Silent, plugged: true));
            Assert.True(epp.Set(Silent, plugged: true, 30));
            Assert.True(epp.Differs(Silent, plugged: true));
            Assert.True(epp.Reset(Silent, plugged: true));
            Assert.Equal(new[] { 60, 60 }, windows.Of(Silent, plugged: true)); // from before Scarlett
        }

        [Fact]
        public void ADefaultWindowsTurnsDownIsSaidAndTheRestAreSet()
        {
            var windows = Windows.LegionGo2().Has(Balanced, 0, 0);
            var epp = windows.With(0, 1);
            windows.Refuses.Add((Balanced, true, 1));
            Assert.Equal((true, false), epp.Settle(AllModes));
            Assert.Equal(new[] { 20, 0 }, windows.Of(Balanced, plugged: true));
            Assert.Equal(new[] { 90, 60 }, windows.Of(Balanced, plugged: false)); // the others all the same
            windows.Refuses.Clear();
            Assert.Equal((true, true), epp.Settle(AllModes));
            Assert.Equal(new[] { 20, 20 }, windows.Of(Balanced, plugged: true));
        }

        [Fact]
        public void AProcessorWithOneKindOfCoreHasOnlyThatWritten()
        {
            var windows = new Windows().Has(Mode, 50, 50);
            var epp = windows.With(0);
            Assert.True(epp.Set(Mode, plugged: true, 20));
            Assert.Equal(new[] { 20, 50 }, windows.Of(Mode, plugged: true));
            Assert.Equal(20, epp.Shown(Mode, plugged: true));
        }

        [Fact]
        public void AChoiceMadeInOnePlanGoesAlongToTheNext()
        {
            var windows = new Windows().Has(Silent, 60, 60).Has(Turbo, 25, 25);
            var epp = windows.With(0, 1);
            Assert.False(epp.Follow(Turbo)); // nothing chosen: plans keep their own
            Assert.Equal(0, windows.Writes);
            Assert.True(epp.Set(Silent, plugged: false, 35));
            Assert.True(epp.Follow(Turbo));
            Assert.Equal(new[] { 35, 35 }, windows.Of(Turbo, plugged: false));
            Assert.Equal(new[] { 25, 25 }, windows.Of(Turbo, plugged: true)); // chosen on battery only
            // A later choice in the second plan comes back to the first.
            Assert.True(epp.Set(Turbo, plugged: false, 80));
            Assert.True(epp.Follow(Silent));
            Assert.Equal(new[] { 80, 80 }, windows.Of(Silent, plugged: false));
            // Put back: each plan its own, and nothing follows any more.
            Assert.True(epp.Reset(Silent, plugged: false));
            Assert.Equal(new[] { 60, 60 }, windows.Of(Silent, plugged: false));
            Assert.Equal(new[] { 25, 25 }, windows.Of(Turbo, plugged: false));
            Assert.False(epp.Follow(Turbo));
        }

        [Fact]
        public void AModesBalanceStaysWithTheMode()
        {
            var windows = new Windows().Has(Mode, 10, 10).Has(Turbo, 25, 25);
            var epp = windows.With(0, 1);
            Assert.True(epp.Set(Mode, plugged: true, 50));
            Assert.False(epp.Follow(Turbo));
            Assert.Equal(new[] { 25, 25 }, windows.Of(Turbo, plugged: true));
        }

        [Fact]
        public void AWriteWindowsTurnsDownIsSaidAndKeptForLater()
        {
            var windows = new Windows().Defaulting(Mode, new[] { 50, 50 }, new[] { 50, 50 });
            var epp = windows.With(0, 1);
            Assert.True(epp.Set(Mode, plugged: true, 20));
            windows.Refuses.Add((Mode, true, 1));
            Assert.False(epp.Set(Mode, plugged: true, 30));
            Assert.False(epp.Reset(Mode, plugged: true));
            Assert.Equal(new[] { 50, 20 }, windows.Of(Mode, plugged: true));
            windows.Refuses.Clear();
            Assert.True(epp.Differs(Mode, plugged: true));
            Assert.True(epp.Reset(Mode, plugged: true));
            Assert.Equal(new[] { 50, 50 }, windows.Of(Mode, plugged: true));
        }

        [Fact]
        public void ARemovedPlanIsForgotten()
        {
            var windows = new Windows().Has(Turbo, 25, 25);
            var epp = windows.With(0, 1);
            Assert.True(epp.Set(Turbo, plugged: true, 60));
            windows.Values.Clear();
            Assert.Null(epp.Shown(Turbo, plugged: true));
            Assert.True(epp.Reset(Turbo, plugged: true));
            Assert.False(epp.Differs(Turbo, plugged: true));
            Assert.Empty(windows.Before);
        }

        [Fact]
        public void TheKindsOfCoreAreReadFromWindowsList()
        {
            static byte[] Cpu(byte cls, int type = 0, int size = 32)
            {
                var entry = new byte[size];
                BitConverter.GetBytes(size).CopyTo(entry, 0);
                BitConverter.GetBytes(type).CopyTo(entry, 4);
                entry[18] = cls;
                return entry;
            }
            static byte[] List(params byte[][] entries) => entries.SelectMany(e => e).ToArray();
            Assert.Equal(new[] { 0, 1 }, ProcessorClasses.Parse(List(Cpu(1), Cpu(1), Cpu(0), Cpu(0)))); // fast ones first, as a Z2 Extreme's
            Assert.Equal(new[] { 0 }, ProcessorClasses.Parse(List(Cpu(0), Cpu(0))));
            Assert.Equal(new[] { 0, 1, 2 }, ProcessorClasses.Parse(List(Cpu(2), Cpu(0, size: 40), Cpu(1))));
            Assert.Equal(new[] { 0 }, ProcessorClasses.Parse(List(Cpu(0), Cpu(1, type: 7), Cpu(9)))); // another kind of entry; a class without settings
            Assert.Empty(ProcessorClasses.Parse(default));
            Assert.Equal(new[] { 1 }, ProcessorClasses.Parse(List(Cpu(1), new byte[32]))); // a size of 0 ends it
        }
    }
}
