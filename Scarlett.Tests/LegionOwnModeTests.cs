using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// A power level in Lenovo's own mode: the helper always knows the boost it takes off should Scarlett end, and a mode the
    /// firmware only names after a sleep is entered again.
    /// </summary>
    public sealed class LegionOwnModeTests
    {
        private static readonly BoostLimits Quiet = new(7, 15, 20), Turbo = new(20, 32, 35);

        /// <summary>The helper as LegionScripts has it: "mode N W" keeps W to go level at, and nothing else does.</summary>
        private sealed class FakeHelper
        {
            internal uint Mode = LenovoFirmware.ModeCustom;
            /// <summary>What it goes level at once Scarlett is gone; 0: it knows of no boost.</summary>
            internal int LevelLater;
            /// <summary>After a hibernate: the limits aren't the mode's until a mode is really changed.</summary>
            internal bool LimitsLost;
            internal bool Silent;
            internal DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
            internal readonly List<string> Sent = new();
            internal readonly List<string> Log = new();

            internal LegionOwnMode Own() => new(Call, ms => Now = Now.AddMilliseconds(ms), () => Now, Log.Add);

            internal string? Call(string request)
            {
                if (request == "state") return Silent ? null : LimitsLost ? $"ok state mode {Mode} spl 35 sppt 37 fppt 45 full 0" : $"ok state mode {Mode} spl 7 sppt 15 fppt 20 full 0";
                Sent.Add(request);
                if (Silent) return null;
                var words = request.Split(' ');
                uint to = uint.Parse(words[1]);
                if (to != Mode) LimitsLost = false;
                Mode = to;
                LevelLater = words.Length == 3 ? int.Parse(words[2]) : 0;
                return $"ok mode now {Mode}";
            }

            /// <summary>Scarlett ends: a boost the helper knows of is taken off.</summary>
            internal bool BoostOutlivesScarlett => LevelLater == 0;
        }

        private static void Put(LegionOwnMode own, uint mode, BoostLimits limits)
        {
            if (own.Run(mode, limits).Mode == mode) own.Level = mode;
        }

        [Fact]
        public void ALevelIsSentOnceAndThenOnlyChecked()
        {
            var helper = new FakeHelper();
            var own = helper.Own();
            Put(own, 1, Quiet);
            Assert.Equal(new[] { "mode 1 7" }, helper.Sent);
            var check = own.Run(1, Quiet);
            Assert.Equal(new OwnModeResult(1, false, 1), check);
            Assert.Single(helper.Sent);
        }

        [Fact]
        public void TheChargerChangesNothingWhileTheLevelStays()
        {
            // Plugged in, the level's limits are its watts alone, and what the firmware reads back is neither those nor the
            // battery's: only the mode counts, so nothing is sent again, at the change or at any check after it.
            var helper = new FakeHelper();
            var own = helper.Own();
            Put(own, 3, Turbo);
            helper.LimitsLost = true; // reads 35 / 37 / 45 W
            for (int check = 0; check < 5; check++)
                Assert.Equal(new OwnModeResult(3, false, 3), own.Run(3, BoostLimits.Level(20)));
            Assert.Equal(new OwnModeResult(3, false, 3), own.Run(3, Turbo));
            Assert.Equal(new[] { "mode 3 20" }, helper.Sent);
            // Entered plugged in: the helper is told the same watts to go level at should Scarlett end.
            var plugged = new FakeHelper();
            Put(plugged.Own(), 3, BoostLimits.Level(20));
            Assert.Equal(20, plugged.LevelLater);
        }

        [Fact]
        public void AModeAlreadyInForceIsSentSoTheHelperKnowsItsBoost()
        {
            // Quiet was there before the level: the limit was "Not set", or Scarlett just took control.
            var helper = new FakeHelper { Mode = 1 };
            Put(helper.Own(), 1, Quiet);
            Assert.False(helper.BoostOutlivesScarlett);
            Assert.Equal(7, helper.LevelLater);
        }

        [Fact]
        public void ANewHelperIsToldTheBoostOnce()
        {
            var helper = new FakeHelper();
            var own = helper.Own();
            Put(own, 3, Turbo);
            // Started anew, with the firmware still in the mode.
            helper.LevelLater = 0;
            own.NewHelper();
            Put(own, 3, Turbo);
            Assert.Equal(20, helper.LevelLater);
            Put(own, 3, Turbo);
            Assert.Equal(new[] { "mode 3 20", "mode 3 20" }, helper.Sent);
        }

        [Theory]
        [InlineData(1u, 2u)]
        [InlineData(2u, 1u)]
        [InlineData(3u, 1u)]
        public void AfterAWakeTheModeIsLeftAndEnteredAgain(uint mode, uint via)
        {
            var helper = new FakeHelper();
            var own = helper.Own();
            Put(own, mode, Quiet);
            helper.Sent.Clear();
            helper.LimitsLost = true;
            own.Woke();
            Put(own, mode, Quiet);
            Assert.False(helper.LimitsLost);
            Assert.Equal(new[] { $"mode {via} 7", $"mode {mode} 7" }, helper.Sent);
            Assert.Equal(mode, helper.Mode);
            // The firmware's event for the mode in between is Scarlett's own, for a while.
            Assert.True(own.IsPassing(via));
            Assert.False(own.IsPassing(mode));
            Assert.False(own.IsPassing(null));
            helper.Now = helper.Now.AddSeconds(11);
            Assert.False(own.IsPassing(via));
            // Once: the next check only reads.
            Put(own, mode, Quiet);
            Assert.Equal(2, helper.Sent.Count);
        }

        [Fact]
        public void AWakeInAnotherModeNeedsNoDetour()
        {
            var helper = new FakeHelper();
            var own = helper.Own();
            own.Woke();
            Put(own, 1, Quiet);
            Assert.Equal(new[] { "mode 1 7" }, helper.Sent);
        }

        [Fact]
        public void WithoutAnAnswerAWakeIsNotForgotten()
        {
            var helper = new FakeHelper();
            var own = helper.Own();
            Put(own, 1, Quiet);
            own.Woke();
            helper.Silent = true;
            Assert.Null(own.Run(1, Quiet).Mode);
            helper.Silent = false;
            helper.Sent.Clear();
            Put(own, 1, Quiet);
            Assert.Equal(new[] { "mode 2 7", "mode 1 7" }, helper.Sent);
        }

        [Fact]
        public void LegionPowerSaysWhenItWokeAndWhenTheHelperAnswers()
        {
            // The two notes above come from the part that needs Windows: both wakes it knows of, and every new connection.
            string source = File.ReadAllText(Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett", "Services", "Power", "LegionPower.cs"));
            Assert.Equal(2, source.Split("_own.Woke();").Length - 1);
            Assert.Contains("_own.NewHelper();", source);
            Assert.Contains("_own.TakeNewHelper()", source);
        }
    }
}
