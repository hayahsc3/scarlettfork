using System;
using System.Collections.Generic;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class AmdSoftwareRulesTests
    {
        [Theory]
        // No game: started, for RSR alone or for a change.
        [InlineData(false, false, false, 0, "Start")]
        [InlineData(true, false, false, 0, "Start")]
        // A game on its way: never, whatever waits.
        [InlineData(false, true, false, 999, "LookAgain")]
        [InlineData(true, true, true, 999, "LookAgain")]
        // In a game: only for a change its preset asked for, once it has had time to load.
        [InlineData(false, false, true, 999, "WhenGameEnds")]
        [InlineData(true, false, true, 29, "LookAgain")]
        [InlineData(true, false, true, 30, "Start")]
        public void NeverWhileAGameLoads(bool changeWaits, bool launching, bool gameRunning, int seconds, string step) =>
            Assert.Equal(step, AmdSoftwareRules.Next(changeWaits, launching, gameRunning, TimeSpan.FromSeconds(seconds)).ToString());

        /// <summary>A driver's limit; <c>picky</c>: like the Legion Go 2's, the number is only taken while the limit is on.</summary>
        private sealed class Driver(bool picky, bool on = false, int fps = 60)
        {
            public bool On = on;
            public int Fps = fps;
            public readonly List<string> Applied = new();
            public bool Number(int n)
            {
                if (picky && !On) return false;
                Fps = n;
                Note();
                return true;
            }
            public bool Turn(bool o) { On = o; Note(); return true; }
            private void Note() { if (On) Applied.Add(Fps.ToString()); }
        }

        [Fact]
        public void ADriverThatTakesTheNumberFirstNeverAppliesItsEarlierOne()
        {
            var d = new Driver(picky: false);
            Assert.True(AmdSoftwareRules.WriteLimit(true, 30, d.Number, d.Turn));
            Assert.Equal(new[] { "30" }, d.Applied);
        }

        [Fact]
        public void TheLegionGo2sEndsAtTheNumberAskedFor()
        {
            var d = new Driver(picky: true);
            Assert.True(AmdSoftwareRules.WriteLimit(true, 30, d.Number, d.Turn));
            Assert.True(d.On);
            Assert.Equal(30, d.Fps);
        }

        [Fact]
        public void OffIsTakenWithANumberTheDriverTurnsDown()
        {
            var d = new Driver(picky: true);
            Assert.True(AmdSoftwareRules.WriteLimit(false, 30, d.Number, d.Turn));
            Assert.False(d.On);
        }

        [Fact]
        public void ANumberNeverTakenIsARefusal() =>
            Assert.False(AmdSoftwareRules.WriteLimit(true, 30, _ => false, _ => true));

        [Fact]
        public void ARefusedSwitchIsARefusal() =>
            Assert.False(AmdSoftwareRules.WriteLimit(true, null, _ => true, _ => false));
    }
}
