using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.FrameLimiter;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Where Quicker trackpad may send movement (TrackpadStartGate).</summary>
    public sealed class TrackpadStartGateTests
    {
        private static readonly TrackpadStartFacts OverScarlett = new(Chosen: true, UpdateChannel.Experimental, "legion-go-2",
            ScarlettScreen: true, DesktopControls: false, FrontIsAdministrator: false, AntiCheat: false);

        private static readonly TrackpadStartFacts WithDesktopControls = OverScarlett with { ScarlettScreen = false, DesktopControls = true };

        [Fact]
        public void OnOverScarlettAndWithDesktopControls()
        {
            Assert.True(TrackpadStartGate.On(OverScarlett));
            Assert.True(TrackpadStartGate.On(WithDesktopControls));
        }

        [Fact]
        public void NeverInAnotherGameOrApp() =>
            Assert.False(TrackpadStartGate.On(OverScarlett with { ScarlettScreen = false }));

        [Fact]
        public void NeverOnTheStableChannelWhateverWasChosen()
        {
            Assert.False(TrackpadStartGate.On(OverScarlett with { Channel = UpdateChannel.Stable }));
            Assert.False(TrackpadStartGate.Offered(UpdateChannel.Stable, "legion-go-2"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("legion-go")]
        [InlineData("legion-go-s")]
        public void OnlyOnAGo2(string? device)
        {
            Assert.False(TrackpadStartGate.On(OverScarlett with { Device = device }));
            Assert.False(TrackpadStartGate.Offered(UpdateChannel.Experimental, device));
        }

        [Fact]
        public void CountingForPalmRejectionHasTheSamePlacesAndAFeatureOfItsOwn()
        {
            var counting = OverScarlett with { Feature = ExperimentalFeature.TrackpadPalmRejection };
            Assert.True(TrackpadStartGate.On(counting));
            Assert.False(TrackpadStartGate.On(counting with { Channel = UpdateChannel.Stable }));
            Assert.False(TrackpadStartGate.On(counting with { ScarlettScreen = false }));
            Assert.False(TrackpadStartGate.On(counting with { AntiCheat = null }));
            Assert.False(TrackpadStartGate.Offered(UpdateChannel.Experimental, "legion-go", ExperimentalFeature.TrackpadPalmRejection));
        }

        [Fact]
        public void SwitchedOffMeansOff()
        {
            Assert.False(TrackpadStartGate.On(OverScarlett with { Chosen = false }));
            Assert.Equal("switched off", TrackpadStartGate.Why(OverScarlett with { Chosen = false }));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(null)] // not known yet, or it doesn't let itself be looked at
        public void NeverOverAnAdministratorsProgram(bool? administrator) =>
            Assert.False(TrackpadStartGate.On(WithDesktopControls with { FrontIsAdministrator = administrator }));

        [Theory]
        [InlineData(true)]
        [InlineData(null)]
        public void NeverWithAntiCheatNear(bool? antiCheat)
        {
            Assert.False(TrackpadStartGate.On(WithDesktopControls with { AntiCheat = antiCheat }));
            Assert.False(TrackpadStartGate.On(OverScarlett with { AntiCheat = antiCheat }));
        }

        private static readonly TrackpadStartFacts NextToASuspendedOne = OverScarlett with { AntiCheat = true, AntiCheatSuspended = true };

        [Fact]
        public void NextToASuspendedGameWithAntiCheatThePointerIsPlacedAndNothingIsSent()
        {
            Assert.True(TrackpadStartGate.Places(NextToASuspendedOne));
            Assert.False(TrackpadStartGate.On(NextToASuspendedOne));
        }

        [Fact]
        public void ItIsPlacedOverScarlettsOwnScreensOnly()
        {
            Assert.False(TrackpadStartGate.Places(NextToASuspendedOne with { ScarlettScreen = false }));
            Assert.False(TrackpadStartGate.Places(NextToASuspendedOne with { ScarlettScreen = false, DesktopControls = true }));
            Assert.False(TrackpadStartGate.Places(NextToASuspendedOne with { DesktopControls = true }));
            Assert.False(TrackpadStartGate.Places(NextToASuspendedOne with { FrontIsAdministrator = null }));
        }

        [Theory]
        [InlineData(false)] // it runs
        [InlineData(null)]  // it can't be told
        public void ItIsNotPlacedUnlessTheGameIsSeenSuspended(bool? suspended) =>
            Assert.False(TrackpadStartGate.Places(NextToASuspendedOne with { AntiCheatSuspended = suspended }));

        [Theory]
        [InlineData(false)] // movement is sent then, as before
        [InlineData(null)]
        public void ItIsNotPlacedWithoutAntiCheat(bool? antiCheat) =>
            Assert.False(TrackpadStartGate.Places(NextToASuspendedOne with { AntiCheat = antiCheat }));

        [Fact]
        public void PlacingFollowsTheSwitchTheChannelAndTheDevice()
        {
            Assert.False(TrackpadStartGate.Places(NextToASuspendedOne with { Chosen = false }));
            Assert.False(TrackpadStartGate.Places(NextToASuspendedOne with { Channel = UpdateChannel.Stable }));
            Assert.False(TrackpadStartGate.Places(NextToASuspendedOne with { Device = "legion-go" }));
        }

        [Fact]
        public void PalmCountingStaysOffNextToASuspendedOne()
        {
            var counting = NextToASuspendedOne with { Feature = ExperimentalFeature.TrackpadPalmRejection };
            Assert.False(TrackpadStartGate.On(counting));
            Assert.False(TrackpadStartGate.Places(counting));
        }

        [Theory]
        [InlineData(0x17EF, 0x61EB, true)]
        [InlineData(0x17EF, 0x61EE, true)]
        [InlineData(0x17EF, 0x61EA, false)]
        [InlineData(0x17EF, 0x61EF, false)]
        [InlineData(0x17EF, 0x6182, false)] // the first Legion Go
        [InlineData(0x0488, 0x61EB, false)]
        public void OnlyTheGo2sPadIsRead(int vendor, int product, bool read) =>
            Assert.Equal(read, TrackpadStartGate.IsPad((uint)vendor, (uint)product));

        private static AntiCheatFacts Game(FolderScan files) => new() { Source = GameSource.Steam, SourceId = "1086940", Folder = @"C:\Games\One", Files = files };

        private static bool Near(AntiCheatFacts[] games, params string[] programs) =>
            TrackpadStartGate.AntiCheatNear(games, new HashSet<string>(programs, StringComparer.OrdinalIgnoreCase));

        [Fact]
        public void AGameWhoseFilesAreCleanIsFine() => Assert.False(Near([Game(new(FolderOutcome.Clean))], "explorer", "bg3"));

        [Fact]
        public void AnyRunningGameWithAntiCheatCounts() =>
            Assert.True(Near([Game(new(FolderOutcome.Clean)), Game(new(FolderOutcome.Found, "BattlEye"))]));

        [Fact]
        public void AGameThatCannotBeLookedAtCounts() => Assert.True(Near([Game(FolderScan.Unknown)]));

        [Theory]
        [InlineData("BEService")]
        [InlineData("EasyAntiCheat_EOS")]
        [InlineData("cs2")] // protected, with nothing in its folder, and not in the library
        public void AntiCheatAmongTheProgramsCountsWithoutAGameInTheLibrary(string program) =>
            Assert.True(Near([], "explorer", program));

        [Fact]
        public void NothingRunningIsFine() => Assert.False(Near([], "explorer", "chrome", "Scarlett"));
    }
}
