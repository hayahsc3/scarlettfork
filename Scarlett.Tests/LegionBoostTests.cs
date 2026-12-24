using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Boost on a Legion Go: Lenovo's limits as the firmware gives them, and when a level runs in Lenovo's own mode.</summary>
    public sealed class LegionBoostTests
    {
        /// <summary>A Go 2's answer, with the values read on one on battery (2026-12-11).</summary>
        private const string Go2 = "ok caps splmin 5 splmax 35 quiet 7 balanced 15 performance 20 slowmax 37 fastmax 45"
            + " quietslow 15 balancedslow 25 performanceslow 32 quietfast 20 balancedfast 30 performancefast 35";

        private static BoostTable? Table(string answer) => LegionBoost.TableFrom(LegionHelperProtocol.Values(answer));

        [Fact]
        public void LenovosLimitsComeFromTheFirmware()
        {
            var table = Table(Go2)!;
            Assert.Equal(new BoostLimits(7, 15, 20), table.Silent);
            Assert.Equal(new BoostLimits(15, 25, 30), table.Performance);
            Assert.Equal(new BoostLimits(20, 32, 35), table.Turbo);
            Assert.Equal(new BoostLimits(35, 37, 45), table.Highest);
            Assert.Equal(LimitBasis.Read, table.Basis);
        }

        [Theory]
        [InlineData("ok caps splmin 5 splmax 35 quiet 7 balanced 15 performance 20")] // a helper before protocol 7
        [InlineData("error bad request")]
        [InlineData("")]
        public void WithoutThemThereIsNoTable(string answer) => Assert.Null(Table(answer));

        [Theory]
        [InlineData("quietslow 15", "quietslow -")]              // not read
        [InlineData("quietslow 15", "quietslow 0")]
        [InlineData("quietslow 15", "quietslow 6")]              // below the steady limit
        [InlineData("performancefast 35", "performancefast 31")] // the fast limit below the slow one
        [InlineData("balanced 15", "balanced 7")]                // two modes at the same watts
        [InlineData("fastmax 45", "fastmax 4500")]               // not watts
        public void ATableThatMakesNoSenseIsNotBelieved(string from, string to) => Assert.Null(Table(Go2.Replace(from, to)));

        [Fact]
        public void ANarrowedRangeAtLowBatteryKeepsLenovosModes()
        {
            var table = Table(Go2.Replace("splmax 35", "splmax 25").Replace("slowmax 37", "slowmax 25").Replace("fastmax 45", "fastmax 30"))!;
            Assert.Equal(new BoostLimits(20, 32, 35), PowerBoost.For(20, table));
        }

        [Fact]
        public void ALimitWrittenPluggedInStaysWithoutBoostUntilOneIsRead()
        {
            Assert.True(LegionBoost.TableStandsOn(PowerSource.Battery));
            Assert.False(LegionBoost.TableStandsOn(PowerSource.Plugged));
            var table = LegionBoost.Usable(Table(Go2), PowerSource.Plugged);
            for (int watts = 5; watts <= 35; watts++)
                Assert.Equal("watts " + watts, LegionBoost.Request(watts, PowerBoost.For(watts, table), new BoostLimits(35, 37, 45)));
        }

        [Fact]
        public void WithStopBoostingALegionsLimitsAreWrittenAsBefore()
        {
            var read = Table(Go2);
            foreach (var source in new[] { PowerSource.Battery, PowerSource.Plugged })
            {
                var table = LegionBoost.Usable(read, source);
                for (int watts = 5; watts <= 35; watts++)
                {
                    // The request 0.2.8 sent, in Custom mode, for a power level as for watts set by hand.
                    var limits = PowerBoost.For(watts, table, stopped: true);
                    Assert.Equal("watts " + watts, LegionBoost.Request(watts, limits, new BoostLimits(35, 37, 45)));
                    foreach (var level in new[] { null, "silent", "perf", "turbo" })
                        Assert.Null(ModeFor(level, watts, source, stopped: true));
                }
            }
        }

        [Fact]
        public void LenovosNumbersAreUsedOnBatteryOnly()
        {
            var read = Table(Go2);
            Assert.Same(read, LegionBoost.Usable(read, PowerSource.Battery));
            Assert.Null(LegionBoost.Usable(read, PowerSource.Plugged));
            Assert.Null(LegionBoost.Usable(null, PowerSource.Battery));
        }

        // ── Lenovo's own modes ──────────────────────────────────────────

        private static readonly PowerSource[] Sources = { PowerSource.Battery, PowerSource.Plugged };
        private static readonly int[] Lenovos = { 7, 15, 20 };

        /// <summary>
        /// The mode a Go 2 runs a limit in, by the steps PowerService.Tick and LegionPower take: the three limits, the level if
        /// it is as Lenovo made it, then the mode. Null: Custom mode.
        /// </summary>
        private static uint? ModeFor(string? level, int watts, PowerSource source, bool stopped = false, bool fanAutomatic = true,
            Dictionary<string, List<int>>? own = null, int[]? levels = null)
        {
            var read = Table(Go2);
            var limits = PowerBoost.For(watts, LegionBoost.Usable(read, source), BoostSettings.Own(own, levels ?? Lenovos, source), stopped);
            return LegionBoost.OwnMode(BoostSettings.LevelAsMade(level, own, source, stopped), limits, read, source, fanAutomatic);
        }

        [Theory]
        [InlineData("silent", 7, 1u)]
        [InlineData("perf", 15, 2u)]
        [InlineData("turbo", 20, 3u)]
        public void AnUnchangedLevelRunsInLenovosOwnMode(string level, int watts, uint mode)
        {
            foreach (var source in Sources)
                Assert.Equal(mode, ModeFor(level, watts, source));
        }

        [Fact]
        public void WhatThePlayerSetRunsInCustomModeOnBothPowerSources()
        {
            foreach (var source in Sources)
                for (int i = 0; i < Lenovos.Length; i++)
                {
                    string level = BoostSettings.Levels[i];
                    int watts = Lenovos[i];
                    // The same watts set by hand; Dynamic, Battery life, download mode and the idle limit are no level either.
                    Assert.Null(ModeFor(null, watts, source));
                    Assert.Null(ModeFor(level, watts, source, stopped: true));
                    Assert.Null(ModeFor(level, watts, source, fanAutomatic: false));
                    // The level's watts changed by one, or ASUS's.
                    Assert.Null(ModeFor(level, watts + 1, source));
                    Assert.Null(ModeFor(level, watts - 1, source));
                    Assert.Null(ModeFor(level, new[] { 13, 17, 25 }[i], source, levels: new[] { 13, 17, 25 }));
                    // Boost limits of the player's own.
                    var own = new Dictionary<string, List<int>> { [BoostSettings.Key(level, source)] = new() { watts + 1, watts + 2 } };
                    Assert.Null(ModeFor(level, watts, source, own: own));
                    // Set for the other power source, they change nothing here.
                    var other = source == PowerSource.Battery ? PowerSource.Plugged : PowerSource.Battery;
                    Assert.NotNull(ModeFor(level, watts, other, own: own));
                }
        }

        [Fact]
        public void ALevelAtAnotherLevelsWattsIsNotThatLevelsMode()
        {
            foreach (var source in Sources)
            {
                Assert.Null(ModeFor("silent", 15, source));
                Assert.Null(ModeFor("turbo", 15, source));
            }
        }

        [Fact]
        public void WithoutLenovosTableEveryLimitIsInCustomMode()
        {
            // An older helper, or a moment after a start: as 0.2.8 ran it.
            foreach (var source in Sources)
                Assert.Null(LegionBoost.OwnMode("turbo", PowerBoost.For(20, null), null, source, fanAutomatic: true));
        }

        [Fact]
        public void PluggedInOnlyALevelsWattsAreCompared()
        {
            // Lenovo's boosts as numbers aren't used there, so a limit that has them is not what a level is there.
            var read = Table(Go2)!;
            Assert.Null(LegionBoost.OwnMode("turbo", read.Turbo, read, PowerSource.Plugged, fanAutomatic: true));
            Assert.Null(LegionBoost.OwnMode("turbo", BoostLimits.Level(20), read, PowerSource.Battery, fanAutomatic: true));
        }

        [Fact]
        public void QuickLaunchRaisesALevelToPerformanceModeAndBack()
        {
            var read = Table(Go2);
            foreach (var source in Sources)
            {
                var table = LegionBoost.Usable(read, source);
                foreach (var (level, watts, mode) in new[] { ("silent", 7, 1u), ("perf", 15, 2u) })
                {
                    var own = PowerBoost.For(watts, table);
                    int raised = QuickLaunchRules.Raised(watts, 20, 35)!.Value;
                    var limits = QuickLaunchRules.Higher(own, PowerBoost.For(raised, table));
                    Assert.Equal(3u, LegionBoost.OwnMode("turbo", limits, read, source, fanAutomatic: true));
                    Assert.Equal(mode, LegionBoost.OwnMode(level, own, read, source, fanAutomatic: true));
                }
                Assert.Null(QuickLaunchRules.Raised(20, 20, 35)); // on Turbo already
            }
        }

        /// <summary>
        /// A plugged-in mode of Lenovo's may draw more than the level's watts, which is no fault: the check that says a limit
        /// isn't holding leaves it alone (PowerService and LegionPower need Windows, so their source is read).
        /// </summary>
        [Fact]
        public void ThePluggedInModeIsNotCalledALimitThatDoesNotHold()
        {
            string Source(string name) => File.ReadAllText(Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett", "Services", "Power", name));
            string service = Source("PowerService.cs");
            Assert.Contains("if (backend.InUnmeasuredMode)", service);
            Assert.Contains("verdict.Limit != WrittenLimit(_applied) || Backend?.InUnmeasuredMode == true) return;", service);
            Assert.Contains("level = BoostSettings.LevelAsMade(level, SettingsStore.Data.BoostLimits, source, SettingsStore.Data.StopBoosting);", service);
            Assert.Contains("InUnmeasuredMode => _last is { } last && !LegionBoost.TableStandsOn(last.Source) && OwnModeFor(last) != null;", Source("LegionPower.cs"));
        }

        [Fact]
        public void ALimitThatBoostsAsksForAllThree()
        {
            var most = new BoostLimits(35, 37, 45);
            Assert.Equal("limits 12 21 26", LegionBoost.Request(12, new BoostLimits(12, 21, 26), most));
            Assert.Equal("watts 12", LegionBoost.Request(12, BoostLimits.Level(12), most));
            // Asked past the range: its end, and no boost that wasn't asked for.
            Assert.Equal("watts 35", LegionBoost.Request(35, BoostLimits.Level(40), most));
            Assert.Equal("limits 35 37 45", LegionBoost.Request(35, new BoostLimits(40, 60, 60), most));
        }

        [Fact]
        public void EveryModelsMostRises()
        {
            foreach (var model in LegionModel.Models)
                Assert.True(model.MostBoost.Steady == model.MaxWatts && model.MostBoost.Slow > model.MaxWatts && model.MostBoost.Fast > model.MostBoost.Slow, model.Name);
        }
    }
}
