using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Windows' own palm rejection off while desktop controls are on, and the player's value back afterwards (WindowsPalmRules).</summary>
    public sealed class WindowsPalmRulesTests
    {
        [Theory]
        [InlineData(true, true, true, true)]
        [InlineData(true, true, false, false)] // Scarlett's own screens, and games played with the controller: nothing else rejects a palm there
        [InlineData(false, true, true, false)]
        [InlineData(true, false, true, false)] // the Stable channel, or another device
        public void OffOnlyWhileDesktopControlsSendKeys(bool chosen, bool offered, bool desktopControls, bool off) =>
            Assert.Equal(off, WindowsPalmRules.OffNow(chosen, offered, desktopControls));

        [Fact]
        public void OffAndBackAndOffAgainAlwaysEndsAtThePlayersValue()
        {
            int windows = 2;
            int? kept = null;
            foreach (bool off in new[] { true, false, true, true, false })
            {
                var (write, keep) = WindowsPalmRules.Next(off, windows, kept, ours: kept != null);
                (windows, kept) = (write ?? windows, keep);
                Assert.Equal(off ? 0 : 2, windows);
            }
            Assert.Null(kept);
        }

        [Fact]
        public void SwitchedOffAndThePlayersValueNoted() =>
            Assert.Equal((0, 2), WindowsPalmRules.Next(off: true, current: 2, kept: null, ours: false));

        [Fact]
        public void PutBackWhenScarlettCloses() =>
            Assert.Equal((2, null), WindowsPalmRules.Next(off: false, current: 0, kept: 2, ours: true));

        [Fact]
        public void AskedAgainWhileOffNothingChanges() =>
            Assert.Equal((null, 2), WindowsPalmRules.Next(off: true, current: 0, kept: 2, ours: true));

        [Fact]
        public void APlayerWhoHasItOffAlreadyKeepsThat()
        {
            Assert.Equal((null, null), WindowsPalmRules.Next(off: true, current: 0, kept: null, ours: false));
            Assert.Equal((null, null), WindowsPalmRules.Next(off: false, current: 0, kept: null, ours: false));
        }

        [Fact]
        public void ChangedInWindowsMeanwhileItIsThePlayersAgain()
        {
            Assert.Equal((null, null), WindowsPalmRules.Next(off: true, current: 1, kept: 2, ours: true));
            Assert.Equal((null, null), WindowsPalmRules.Next(off: false, current: 1, kept: 2, ours: true));
        }

        [Fact]
        public void AfterACrashTheNextRunKeepsTheNotedValueAndStillPutsItBack()
        {
            Assert.Equal((null, 2), WindowsPalmRules.Next(off: true, current: 0, kept: 2, ours: false));
            // The feature is off by then (the Stable channel, or its switch): put back at once.
            Assert.Equal((2, null), WindowsPalmRules.Next(off: false, current: 0, kept: 2, ours: false));
        }

        [Fact]
        public void AfterACrashAndANewSignInTheValueIsNotedAfresh() =>
            Assert.Equal((0, 3), WindowsPalmRules.Next(off: true, current: 3, kept: 2, ours: false));

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void WhateverIsSwitchedOffCanBePutBack(int players)
        {
            var (write, keep) = WindowsPalmRules.Next(off: true, players, kept: null, ours: false);
            Assert.Equal(0, write);
            int? noted = WindowsPalmRules.Read(keep.ToString());
            Assert.Equal((players, null), WindowsPalmRules.Next(off: false, current: 0, noted, ours: true));
        }

        [Fact]
        public void AValueWindowsMayAddLaterIsLeftAlone() =>
            Assert.Equal((null, null), WindowsPalmRules.Next(off: true, current: 5, kept: null, ours: false));

        [Theory]
        [InlineData("2", 2)]
        [InlineData(" 3\n", 3)]
        [InlineData("4", 4)] // least sensitive, the last one Windows has
        [InlineData("5", null)]
        [InlineData("0", null)]
        [InlineData("7", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void ANoteThatIsNoPlayersValueIsNotUsed(string? noted, int? value) => Assert.Equal(value, WindowsPalmRules.Read(noted));
    }
}
