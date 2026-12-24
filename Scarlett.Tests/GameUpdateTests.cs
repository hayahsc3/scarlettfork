using Scarlett.Models;
using Scarlett.Services.Downloads;
using Scarlett.Services.Updates;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public class GameUpdateTests
    {
        private static Func<string, string?> Manifest(params (string Name, string Value)[] fields) =>
            name => fields.FirstOrDefault(f => f.Name == name).Value;

        [Theory]
        [InlineData(4, false, false)]           // installed, nothing to do
        [InlineData(6, true, false)]            // an update is required
        [InlineData(4 | 2 | 1024, true, true)]  // started, as seen on the Legion Go 2 (1030)
        [InlineData(4 | 2 | 512, true, false)]  // paused
        [InlineData(4 | 2 | 512 | 1024, true, false)]
        [InlineData(4 | 0x100000, true, true)]  // downloading
        [InlineData(2 | 1024, false, false)]    // an install, not an update
        [InlineData(0, false, false)]
        public void SteamsFlagsTellAnUpdate(int flags, bool due, bool working)
        {
            Assert.Equal(due, SteamUpdate.Due(flags));
            Assert.Equal(working, SteamUpdate.Working(flags));
            Assert.Equal((flags & 4) != 0 && !due, SteamUpdate.Finished(flags));
        }

        [Fact]
        public void ASteamManifestGivesTheSizeLeftAndTheVersions()
        {
            var fields = Manifest(("StateFlags", "1030"), ("buildid", "100"), ("TargetBuildID", "105"), ("BytesToDownload", "3000"), ("BytesDownloaded", "1000"));
            Assert.Equal(new GameUpdate("steam:10", GameSource.Steam, "100", "105", 2000, true, GameUpdatePhase.Working), SteamUpdate.Read("10", fields, steamRunning: true));
            // Steam was closed in the middle: nobody is at it.
            Assert.Equal(GameUpdatePhase.Waiting, SteamUpdate.Read("10", fields, steamRunning: false)!.Phase);
        }

        [Fact]
        public void ASteamUpdateWhoseVersionAndSizeArentKnownYetIsStillOne()
        {
            var update = SteamUpdate.Read("10", Manifest(("StateFlags", "6"), ("buildid", "100"), ("TargetBuildID", "0")), true)!;
            Assert.Null(update.Available);
            Assert.Equal(0, update.Bytes);
            Assert.Null(SteamUpdate.Read("10", Manifest(("StateFlags", "4")), true));
            Assert.Null(SteamUpdate.Read("10", Manifest(), true));
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData("", false)]
        [InlineData("0", false)]
        [InlineData("1", true)]  // only when I launch it
        [InlineData("2", false)] // high priority
        [InlineData("3", true)]  // not known: left alone
        public void SteamsOwnChoiceForAGameIsRead(string? behavior, bool onlyAtLaunch)
        {
            var fields = behavior == null ? Manifest(("StateFlags", "6")) : Manifest(("StateFlags", "6"), ("AutoUpdateBehavior", behavior));
            Assert.Equal(onlyAtLaunch, SteamUpdate.Read("10", fields, steamRunning: true)!.OnlyAtLaunch);
        }

        [Theory]
        [InlineData(null, true, false, true)]
        [InlineData(null, true, true, false)]  // Steam was told to leave it until it is launched
        [InlineData(null, false, false, false)]
        [InlineData(true, true, true, true)]   // Always, chosen here, counts for more
        [InlineData(true, false, false, true)]
        [InlineData(false, true, false, false)]
        public void AGameIsUpdatedByItselfOnlyWhereThePlayerWantsIt(bool? own, bool setting, bool onlyAtLaunch, bool updates) =>
            Assert.Equal(updates, GameUpdateRules.UpdatesItself(own, setting, onlyAtLaunch));

        [Fact]
        public void NoGameIsUpdatedByItselfUntilThePlayerTurnsItOn()
        {
            var settings = new ScarlettSettingsData();
            bool Updates(string key) => GameUpdateRules.UpdatesItself(settings.GameAutoUpdate.TryGetValue(key, out bool own) ? own : null, settings.AutomaticGameUpdates, onlyAtLaunch: false);
            Assert.False(Updates("epic:Fern"));

            // "Always" for one game is the player's own choice: that game alone, with the setting still off.
            settings.GameAutoUpdate["epic:Fern"] = true;
            Assert.True(Updates("epic:Fern"));
            Assert.False(Updates("epic:Moss"));
        }

        [Fact]
        public void WhatATestBuildSavedAsItsDefaultDoesNotTurnItOn()
        {
            var read = System.Text.Json.JsonSerializer.Deserialize<ScarlettSettingsData>("{ \"AutoGameUpdates\": true }")!;
            Assert.False(read.AutomaticGameUpdates);
        }

        private static QueueEntry Job(DownloadState state, bool held = false, bool inTurn = false) =>
            new(state, Started: true, held, CanPause: true, inTurn);

        [Fact]
        public void PlayAsksToContinueAnUpdateThatIsPaused()
        {
            // The charger was pulled, another game was started, or the player paused it: some files are new, some old.
            Assert.Equal(PlayAnswer.AskToContinue, GameUpdateRules.WhenPlayed(Job(DownloadState.Paused), begun: true, cutOff: true));
            Assert.Equal(PlayAnswer.AskToContinue, GameUpdateRules.WhenPlayed(Job(DownloadState.Paused), begun: true, cutOff: false));
            Assert.Equal(PlayAnswer.AskToContinue, GameUpdateRules.WhenPlayed(Job(DownloadState.Queued, held: true), begun: false, cutOff: true));
            Assert.Equal(PlayAnswer.AskToContinue, GameUpdateRules.WhenPlayed(Job(DownloadState.WaitingForGame, held: true), begun: false, cutOff: true));
        }

        [Theory]
        [InlineData(DownloadState.Starting, false)]
        [InlineData(DownloadState.Downloading, false)]
        [InlineData(DownloadState.Installing, false)]
        [InlineData(DownloadState.Queued, false)]
        [InlineData(DownloadState.Paused, true)] // it goes on when its turn comes
        public void PlaySaysThatItIsStillUpdatingWhileTheUpdateGoesOn(DownloadState state, bool inTurn) =>
            Assert.Equal(PlayAnswer.StillUpdating, GameUpdateRules.WhenPlayed(Job(state, inTurn: inTurn), begun: true, cutOff: true));

        [Fact]
        public void PlayStartsAGameWhoseFilesTheUpdateHasNotTouched()
        {
            Assert.Equal(PlayAnswer.Start, GameUpdateRules.WhenPlayed(null, begun: false, cutOff: false));
            Assert.Equal(PlayAnswer.Start, GameUpdateRules.WhenPlayed(Job(DownloadState.Queued), begun: false, cutOff: false));
            Assert.Equal(PlayAnswer.Start, GameUpdateRules.WhenPlayed(Job(DownloadState.Paused), begun: false, cutOff: false));
            Assert.Equal(PlayAnswer.AskToFinish, GameUpdateRules.WhenPlayed(null, begun: false, cutOff: true));
        }

        private const string Header = "App name,App title,Installed version,Available version,Update available,Install size,Install path,Platform\n";

        [Fact]
        public void EpicsAnswerListsTheGamesWithAnUpdate()
        {
            var found = EpicUpdateCheck.Read(0, Header + "Fern,\"Fern, the Game\",1.0,1.1,True,5,C:\\Games\\Fern,Windows\nMoss,Moss,2.0,2.0,False,5,C:\\Games\\Moss,Windows\n", "")!;
            Assert.Equal(new[] { "Fern" }, found.Keys);
            Assert.Equal(("1.0", "1.1"), (found["Fern"].Installed, found["Fern"].Available));
        }

        [Fact]
        public void ACheckThatCouldntSignInOrBeReadIsNoAnswer()
        {
            string rows = Header + "Fern,Fern,1.0,1.0,False,5,C:\\Games\\Fern,Windows\n";
            Assert.NotNull(EpicUpdateCheck.Read(0, rows, ""));
            Assert.Null(EpicUpdateCheck.Read(0, rows, "[cli] ERROR: Login failed! Not checking for updates."));
            Assert.Null(EpicUpdateCheck.Read(1, rows, ""));
            Assert.Null(EpicUpdateCheck.Read(0, "", ""));
            Assert.Null(EpicUpdateCheck.Read(0, "something else\n", ""));
        }

        [Fact]
        public void QuotedValuesMayHoldCommasQuotesAndLineBreaks() =>
            Assert.Equal(new[] { "a", "b,\"c\"\nd", "" }, EpicUpdateCheck.Csv("a,\"b,\"\"c\"\"\nd\",\r\n").Single());

        [Fact]
        public void TheInstalledVersionsLeaveOutDlcAndSurviveABrokenFile()
        {
            var versions = EpicUpdateCheck.InstalledVersions("""{"Fern":{"version":"1.0","is_dlc":false},"FernDlc":{"version":"1.0","is_dlc":true},"Moss":{}}""");
            Assert.Equal(new[] { "Fern", "Moss" }, versions.Keys.OrderBy(k => k));
            Assert.Null(versions["Moss"]);
            Assert.Empty(EpicUpdateCheck.InstalledVersions("{"));
            Assert.Empty(EpicUpdateCheck.InstalledVersions(null));
        }

        [Fact]
        public void AnEpicUpdateIsOverOnceTheGameHasAnotherVersion()
        {
            var found = new Dictionary<string, KeptUpdate>
            {
                ["Fern"] = new() { Installed = "1.0", Available = "1.1" },
                ["Moss"] = new() { Installed = "2.0", Available = "2.1" },
                ["Gone"] = new() { Installed = "3.0", Available = "3.1" },
            };
            var installed = new Dictionary<string, string?> { ["Fern"] = "1.0", ["Moss"] = "2.1", ["Reed"] = "4.0" };
            var updates = GameUpdateRules.Epic(installed, found, id => id == "Reed");
            Assert.Equal(new[]
            {
                new GameUpdate("epic:Fern", GameSource.Epic, "1.0", "1.1", 0, true),
                new GameUpdate("epic:Reed", GameSource.Epic, "4.0", null, 0, true, GameUpdatePhase.Interrupted),
            }, updates);
        }

        [Fact]
        public void ASkippedVersionStaysSkippedUntilAnotherComes()
        {
            var update = new GameUpdate("epic:Fern", GameSource.Epic, "1.0", "1.1", 0, true);
            var skip = new KeptUpdate { Installed = "1.0", Available = "1.1" };
            Assert.True(GameUpdateRules.Skipped(update, skip));
            Assert.False(GameUpdateRules.Skipped(update, null));
            Assert.False(GameUpdateRules.Skipped(update with { Available = "1.2" }, skip));
            Assert.False(GameUpdateRules.Skipped(update with { Installed = "1.1", Available = "1.2" }, skip));
            // Steam tells the version late: learning it isn't a new one.
            Assert.True(GameUpdateRules.Skipped(update, new() { Installed = "1.0" }));
            Assert.True(GameUpdateRules.Skipped(update with { Available = null }, skip));
            // Half old, half new files: that can't be left.
            Assert.False(GameUpdateRules.Skipped(update with { Phase = GameUpdatePhase.Interrupted }, skip));
        }

        [Fact]
        public void ACheckIsDueOnceADayAndAfterTheClockWasSetBack()
        {
            var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
            long Hours(double hours) => now.AddHours(hours).ToUnixTimeSeconds();
            Assert.True(GameUpdateRules.CheckDue(0, now));
            Assert.False(GameUpdateRules.CheckDue(Hours(-23), now));
            Assert.True(GameUpdateRules.CheckDue(Hours(-24), now));
            Assert.True(GameUpdateRules.CheckDue(Hours(48), now));
        }

        [Theory]
        [InlineData(false, true, false, false, true)]
        [InlineData(true, true, false, false, false)]  // someone plays
        [InlineData(false, false, false, false, false)] // on battery
        [InlineData(false, true, true, false, false)]  // paid by use, or no connection
        [InlineData(false, true, false, true, false)]  // battery saver
        public void UpdatesRunByThemselvesOnlyOnTheChargerWithNobodyPlaying(bool playing, bool pluggedIn, bool metered, bool saver, bool may) =>
            Assert.Equal(may, GameUpdateRules.MayUpdateByItself(playing, pluggedIn, metered, saver));

        [Fact]
        public void AnUpdateByItselfLeavesRoomOnTheDrive()
        {
            Assert.Equal((3L << 30) + (5L << 30), GameUpdateRules.RoomNeeded(3L << 30));
            Assert.Equal(10L << 30, GameUpdateRules.RoomNeeded(0)); // Epic doesn't tell the size before
        }

        [Fact]
        public void SteamSaysTheSizeOnlyOfAnUpdateItIsAt()
        {
            static (long, long) Size(string flags, string stage, string staged) => SteamUpdate.Size(name => name switch
            {
                "StateFlags" => flags, "BytesToStage" => stage, "BytesStaged" => staged, "BytesToDownload" => "900", "BytesDownloaded" => "300", _ => null,
            });
            Assert.Equal((0L, 0L), Size("6", "5000", "1000")); // due, not begun
            Assert.Equal((5000L, 1000L), Size("1030", "5000", "1000"));
            Assert.Equal((900L, 300L), Size("1030", "0", "0"));
        }

        [Fact]
        public void AnUpdateSteamLetsLieIsGivenUp()
        {
            var stall = new SteamStall(SteamStall.GivenUp);
            var at = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
            bool Look(double seconds, string manifest = "a", ulong downloaded = 0, long traffic = 0)
            {
                bool stuck = false;
                for (var until = at.AddSeconds(seconds); at < until;) stuck = stall.Stuck(at = at.AddSeconds(2), manifest, downloaded, traffic);
                return stuck;
            }
            Assert.False(Look(290));
            Assert.True(Look(20));
            Assert.False(Look(2, traffic: SteamStall.AtWork)); // Steam checks files
            Assert.False(Look(290, traffic: SteamStall.AtWork));
            Assert.False(Look(2, "b", traffic: SteamStall.AtWork));
            at = at.AddHours(8); // the device slept
            Assert.False(Look(290, "b", traffic: SteamStall.AtWork));
            stall.Rest(); // a game was played
            Assert.False(Look(290, "b", traffic: SteamStall.AtWork));
            Assert.True(Look(20, "b", traffic: SteamStall.AtWork));
        }

        [Fact]
        public void UpdateAllLeavesOutOpenGamesAndTheOnesTheStoreIsAt()
        {
            var a = new GameUpdate("steam:1", GameSource.Steam, "1", null, 0, true);
            var b = a with { Key = "steam:2", Phase = GameUpdatePhase.Working };
            var c = a with { Key = "steam:3" };
            var d = a with { Key = "epic:Reed", Phase = GameUpdatePhase.Interrupted };
            Assert.Equal(new[] { a, d }, GameUpdateRules.ForUpdateAll(new[] { a, b, c, d }, key => key == "steam:3"));
        }
    }
}
