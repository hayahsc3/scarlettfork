using Scarlett.Services;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class PreloadRulesTests
    {
        private const long GB = 1L << 30;
        private static readonly PreloadFacts Quiet = new(Plugged: true, LeftAlone: true, Busy: false, FreeMemory: 9 * GB, RoomForFrozen: null);

        [Fact]
        public void StartsInAQuietMomentOnTheCharger() => Assert.Null(PreloadRules.WaitsFor(Quiet));

        // What a launcher costs on battery isn't measured: on the charger only until it is (2026-12-23).
        [Fact]
        public void NothingIsStartedOnBattery() => Assert.NotNull(PreloadRules.WaitsFor(Quiet with { Plugged = false }));

        [Fact]
        public void NothingIsStartedBesideAGameOrUnderThePlayersFingers()
        {
            Assert.NotNull(PreloadRules.WaitsFor(Quiet with { Busy = true }));
            Assert.NotNull(PreloadRules.WaitsFor(Quiet with { LeftAlone = false }));
        }

        [Theory]
        [InlineData(4 * GB, true)]
        [InlineData(4 * GB - 1, false)]
        [InlineData(0, false)] // Windows didn't say
        public void NothingIsStartedWithLittleMemoryLeft(long free, bool starts) =>
            Assert.Equal(starts, PreloadRules.WaitsFor(Quiet with { FreeMemory = free }) == null);

        // Otherwise the launcher would have a frozen game closed at the next launch.
        [Theory]
        [InlineData(4 * GB, true)]
        [InlineData(1 * GB, false)]
        [InlineData(-2 * GB, false)]
        public void AFrozenGameIsWorthMoreThanALauncher(long room, bool starts) =>
            Assert.Equal(starts, PreloadRules.WaitsFor(Quiet with { RoomForFrozen = room }) == null);

        [Fact]
        public void EveryInstalledLauncherIsChosenUntilThePlayerTakesOneOut()
        {
            string[] installed = { "steam", "ubisoft", "ea" };
            Assert.Equal(installed, PreloadRules.Chosen(installed, Array.Empty<string>(), Array.Empty<string>()));
            Assert.Equal(new[] { "steam" }, PreloadRules.Chosen(installed, new[] { "ea" }, new[] { "ubisoft" }));
            Assert.Empty(PreloadRules.Chosen(Array.Empty<string>(), new[] { "steam" }, Array.Empty<string>()));
        }

        private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

        [Fact]
        public void ALauncherWithoutAWindowIsDoneAfterAMinute()
        {
            var watch = new PreloadWatch();
            Assert.Equal(PreloadLook.Nothing, watch.Look(S(5), window: false, permission: false));
            Assert.Equal(PreloadLook.Nothing, watch.Look(S(59), window: false, permission: false));
            Assert.Equal(PreloadLook.Quiet, watch.Look(S(60), window: false, permission: false));
        }

        // Steam updating itself shows a small window for a few seconds, then comes up quietly.
        [Fact]
        public void AWindowThatGoesAwayByItselfCountsAsQuiet()
        {
            var watch = new PreloadWatch();
            Assert.Equal(PreloadLook.PutBehind, watch.Look(S(5), window: true, permission: false));
            Assert.Equal(PreloadLook.Nothing, watch.Look(S(10), window: true, permission: false));
            Assert.Equal(PreloadLook.Nothing, watch.Look(S(14), window: false, permission: false));
            Assert.Equal(PreloadLook.Quiet, watch.Look(S(60), window: false, permission: false));
        }

        [Fact]
        public void AWindowThatStaysWantsThePlayer()
        {
            var watch = new PreloadWatch();
            Assert.Equal(PreloadLook.PutBehind, watch.Look(S(20), window: true, permission: false));
            Assert.Equal(PreloadLook.Nothing, watch.Look(S(25), window: true, permission: false));
            Assert.Equal(PreloadLook.NeedsYou, watch.Look(S(30), window: true, permission: false));
        }

        [Fact]
        public void TheFrontIsTakenBackOnceOnly()
        {
            var watch = new PreloadWatch();
            Assert.Equal(PreloadLook.PutBehind, watch.Look(S(5), window: true, permission: false));
            Assert.Equal(PreloadLook.Nothing, watch.Look(S(10), window: false, permission: false));
            Assert.Equal(PreloadLook.Nothing, watch.Look(S(15), window: true, permission: false));
        }

        [Fact]
        public void AWindowThatComesAtTheEndIsStillWatched()
        {
            var watch = new PreloadWatch();
            Assert.Equal(PreloadLook.PutBehind, watch.Look(S(58), window: true, permission: false));
            Assert.Equal(PreloadLook.Nothing, watch.Look(S(63), window: true, permission: false));
            Assert.Equal(PreloadLook.NeedsYou, watch.Look(S(68), window: true, permission: false));
        }

        [Fact]
        public void APermissionPromptIsForThePlayer() =>
            Assert.Equal(PreloadLook.NeedsYou, new PreloadWatch().Look(S(5), window: false, permission: true));

        private const string Upc = @"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\upc.exe";

        [Theory]
        [InlineData("\"" + Upc + "\" -quiet", "-quiet")]
        [InlineData("\"" + Upc + "\"", "")]
        [InlineData(Upc + " -a -b", "-a -b")]                                   // spaces in the path, no quotes
        [InlineData("\"c:/program files (x86)/ubisoft/ubisoft game launcher/UPC.EXE\" -quiet", "-quiet")]
        [InlineData("\"C:\\Other\\upc.exe\" -quiet", null)]                     // another install
        [InlineData("\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent", null)]
        [InlineData("\"" + Upc, null)]                                          // a quote that never closes
        [InlineData("", null)]
        [InlineData("rundll32 something", null)]
        public void ALaunchersOwnStartUpEntrySaysHowItStartsQuietly(string command, string? expected) =>
            Assert.Equal(expected, StartUpEntry.Arguments(command, Upc));

        // As the EA app put it there on a Legion Go 2.
        [Fact]
        public void TheEaAppsOwnEntryIsRecognised() => Assert.Equal("-silentOs", StartUpEntry.Arguments(
            "\"C:\\Program Files\\Electronic Arts\\EA Desktop\\EA Desktop\\EALauncher.exe\" -silentOs",
            @"C:\Program Files\Electronic Arts\EA Desktop\EA Desktop\EALauncher.exe"));

        [Theory]
        [InlineData("\"C:\\Program Files (x86)\\Battle.net\\Battle.net.exe\" --uri=\"%1\"", "C:\\Program Files (x86)\\Battle.net\\Battle.net.exe")]
        [InlineData("C:\\Games\\Epic Games\\Launcher\\EpicGamesLauncher.exe %1", "C:\\Games\\Epic Games\\Launcher\\EpicGamesLauncher.exe")]
        [InlineData("\"C:\\Program Files (x86)\\Battle.net", null)]
        [InlineData("%1", null)]
        public void WhatOpensALaunchersLinksSaysWhereItIs(string command, string? expected) =>
            Assert.Equal(expected, StartUpEntry.Program(command));
    }
}
