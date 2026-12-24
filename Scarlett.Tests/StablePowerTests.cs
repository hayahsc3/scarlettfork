using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// From 0.2.9 power limits boost on both update channels. What each Ally is written on Stable as on Experimental is
    /// written down here, not worked out, so a change anywhere on the way to the firmware shows; and with Stop boosting it is
    /// what 0.2.8 wrote. Only Quick launch and Windows' own power mode ask for the channel.
    /// </summary>
    public sealed class StablePowerTests
    {
        private static readonly PowerSource[] Sources = { PowerSource.Battery, PowerSource.Plugged };

        /// <summary>Each Ally as 0.2.8 had it: its board, and its lowest and highest limit.</summary>
        private static readonly (string Board, int Lowest, int Highest)[] Allys =
        {
            ("RC71LA", 7, 30), ("RC72LA", 7, 35), ("RC73YA", 7, 20), ("RC73XA", 5, 35), ("RC74XA", 5, 35),
        };

        public static IEnumerable<object[]> EveryAlly() => Allys.Select(a => new object[] { a.Board, a.Lowest, a.Highest });

        private static AllyModel Ally(string board) => AllyModel.Match("ASUSTeK COMPUTER INC.", "", "", board)!;

        /// <summary>What reaches an Ally's firmware for a limit, by the steps PowerService and AllyPower take.</summary>
        private static BoostLimits Written(AllyModel ally, int watts, PowerSource source, bool stopped = false) =>
            ally.PowerLimits(PowerBoost.For(watts, ally.MakersLimits(source), stopped: stopped), ally.LowestWatts);

        /// <summary>
        /// Nothing about power asks for the update channel but Quick launch and Windows' own power mode, so Stable can't differ from Experimental in
        /// anything else: the limits, the levels, Stop boosting, the helper and the update page.
        /// </summary>
        [Fact]
        public void OnlyQuickLaunchAndWindowsPowerModeAskForTheChannel()
        {
            string root = Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett");
            var files = Directory.GetFiles(Path.Combine(root, "Services", "Power"), "*.cs")
                .Concat(new[] { "LegionBoost", "LegionHelperProtocol", "LegionLink", "LegionOwnMode", "LegionPowerLevels" }
                    .Select(name => Path.Combine(root, "Services", "Devices", "Legion", name + ".cs")))
                .Append(Path.Combine(root, "Services", "Devices", "Ally", "AllyPowerLevels.cs"))
                .Append(Path.Combine(root, "Pages", "FeatureSteps.PowerBoost.cs"))
                .Append(Path.Combine(root, "Pages", "UpdatePage.xaml.cs"));
            var asking = files.Where(file => File.ReadAllText(file) is var text
                && (text.Contains("ExperimentalFeatures.", StringComparison.Ordinal) || text.Contains("UpdateChannel", StringComparison.Ordinal)));
            Assert.Equal(new[] { "QuickLaunch.cs", "WindowsPower.cs", "WindowsPowerRules.cs" }, asking.Select(file => Path.GetFileName(file)).OrderBy(name => name, StringComparer.Ordinal));
            Assert.Contains("Offered => PowerService.Supported && ExperimentalFeatures.IsOn(ExperimentalFeature.QuickLaunch);",
                File.ReadAllText(Path.Combine(root, "Services", "Power", "QuickLaunch.cs")));
        }

        [Theory]
        [MemberData(nameof(EveryAlly))]
        public void WithStopBoostingEveryAllyWritesThreeEqualLimitsAsBefore(string board, int lowest, int highest)
        {
            var ally = Ally(board);
            lowest = Math.Min(lowest, ally.LowestWatts); // the Xbox Ally's Silent is 6 W now
            foreach (var source in Sources)
                for (int watts = 1; watts <= 60; watts++)
                {
                    int limit = watts < lowest ? lowest : watts > highest ? highest : watts;
                    Assert.Equal(new BoostLimits(limit, limit, limit), Written(ally, watts, source, stopped: true));
                }
        }

        [Theory]
        [InlineData("RC71LA", 7)]
        [InlineData("RC72LA", 7)]
        [InlineData("RC73YA", 6)]
        [InlineData("RC73XA", 5)]
        [InlineData("RC74XA", 5)]
        public void TheLowestLimitIsTheModelsOrItsSilent(string board, int lowest) => Assert.Equal(lowest, Ally(board).LowestWatts);

        [Theory]
        [InlineData("RC71LA", 10, 15, 25, 30)]
        [InlineData("RC72LA", 13, 17, 25, 30)]
        [InlineData("RC73YA", 6, 15, 20, 20)]
        [InlineData("RC73XA", 13, 17, 25, 35)]
        [InlineData("RC74XA", 13, 17, 25, 35)]
        public void ThePowerLevelsHaveArmouryCratesWatts(string board, int silent, int performance, int turbo, int plugged)
        {
            var ally = Ally(board);
            Assert.Equal(new[] { silent, performance, turbo }, ally.LevelsOn(PowerSource.Battery));
            Assert.Equal(new[] { silent, performance, plugged }, ally.LevelsOn(PowerSource.Plugged));
            Assert.InRange(silent, ally.LowestWatts, ally.MaxWatts);
            Assert.InRange(plugged, turbo, ally.MaxWatts);
            // The same steady watts Armoury Crate's limits are kept for: a level's boost is its mode's own.
            foreach (var source in Sources)
                if (ally.MakersLimits(source) is { } table)
                    Assert.Equal(table.Modes.Select(mode => mode.Steady), ally.LevelsOn(source));
        }

        [Theory]
        [InlineData("RC71LA", "10/14/17 15/20/25 25/30/35", "10/14/17 15/20/25 30/43/53")]
        [InlineData("RC72LA", "13/13/13 17/24/29 25/30/35", "13/13/13 17/24/29 30/43/53")]
        [InlineData("RC73YA", "6/6/6 15/15/15 20/20/20", "6/6/6 15/15/15 20/20/20")] // its boost isn't known
        [InlineData("RC73XA", "13/19/23 17/24/30 25/30/35", "13/19/23 17/24/30 35/45/55")]
        [InlineData("RC74XA", "13/13/23 17/17/30 25/25/35", "13/13/23 17/17/30 35/35/55")]
        public void WhatThePowerLevelsWrite(string board, string battery, string plugged)
        {
            var ally = Ally(board);
            string All(PowerSource source) => string.Join(" ", ally.LevelsOn(source).Select(watts => Written(ally, watts, source)));
            Assert.Equal(battery, All(PowerSource.Battery));
            Assert.Equal(plugged, All(PowerSource.Plugged));
        }

        /// <summary>Levels set by hand in 0.2.8 (ScarlettSettingsData.PowerLevelWatts) stay after the update, on both power sources.</summary>
        [Theory]
        [MemberData(nameof(EveryAlly))]
        public void ALevelThePlayerSetStays(string board, int lowest, int highest)
        {
            var ally = Ally(board);
            var set = new Dictionary<string, int> { ["silent"] = lowest + 1, ["perf"] = 16, ["turbo"] = highest - 1 };
            foreach (var source in Sources)
            {
                Assert.Equal(new[] { lowest + 1, 16, highest - 1 }, PowerLevelRules.Watts(ally.LevelsOn(source), set, ally.LowestWatts, ally.MaxWatts));
                // One alone, too: the others follow Armoury Crate's.
                var one = PowerLevelRules.Watts(ally.LevelsOn(source), new Dictionary<string, int> { ["turbo"] = highest - 1 }, ally.LowestWatts, ally.MaxWatts);
                Assert.Equal(highest - 1, one[2]);
                Assert.Equal(ally.LevelsOn(source)[0], one[0]);
            }
        }
    }
}
