using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The app's English strings by key, for code that takes its text from outside.</summary>
    internal static class EnglishStrings
    {
        private static readonly Lazy<XDocument> File = new(() => XDocument.Load(PathOf()));

        public static string Get(string key) =>
            File.Value.Root!.Elements("data").Single(e => (string?)e.Attribute("name") == key).Element("value")!.Value;

        private static string PathOf([CallerFilePath] string here = "") =>
            Path.Combine(Path.GetDirectoryName(here)!, "..", "Scarlett", "Strings", "en-US", "Resources.resw");
    }

    public sealed class SteamRetryTests
    {
        private static readonly DateTime Start = new(2026, 12, 22, 10, 50, 54, DateTimeKind.Utc);
        private static DateTime At(double seconds) => Start.AddSeconds(seconds);

        [Fact]
        public void AsksNowAndThenFurtherApartEachTime()
        {
            var retry = new SteamRetry(Start, online: true, tokenUsable: true);
            double at = 0;
            foreach (var gap in SteamRetry.Gaps.Append(SteamRetry.Gaps[^1]))
            {
                at += gap.TotalSeconds;
                Assert.False(retry.Due(At(at - 1), true, true, false));
                Assert.True(retry.Due(At(at), true, true, false));
                retry.Tried(At(at));
            }
        }

        [Fact]
        public void TheFirstGapIsLongerThanTheMinuteInWhichTheSignInIsNotRenewedAgain() =>
            Assert.True(SteamRetry.Gaps[0] > TimeSpan.FromMinutes(1));

        [Fact]
        public void NeverAsksWithoutANetworkAndSoonAfterItIsBack()
        {
            // As in the report: just woken, no network yet.
            var retry = new SteamRetry(Start, online: false, tokenUsable: false);
            Assert.False(retry.Due(At(3600), false, false, false));
            Assert.False(retry.Due(At(3605), true, false, false));
            Assert.False(retry.Due(At(3607), true, false, false));
            Assert.True(retry.Due(At(3610), true, false, false));
        }

        [Fact]
        public void AsksAtOnceWhenTheSignInIsBack()
        {
            var retry = new SteamRetry(Start, online: true, tokenUsable: false);
            Assert.False(retry.Due(At(5), true, false, true));
            Assert.True(retry.Due(At(10), true, true, false));
            retry.Tried(At(12));
            Assert.False(retry.Due(At(15), true, true, false)); // refused for another reason: not again at once
        }

        [Fact]
        public void ASignInThatCameBackOfflineIsUsedOnceThereIsANetwork()
        {
            var retry = new SteamRetry(Start, online: true, tokenUsable: false);
            Assert.False(retry.Due(At(5), false, true, false));
            Assert.True(retry.Due(At(10), true, true, false));
        }

        [Fact]
        public void AnExpiredSignInIsHardlyAskedAbout()
        {
            var retry = new SteamRetry(Start, online: true, tokenUsable: false);
            Assert.False(retry.Due(At(29 * 60), true, false, true));
            Assert.True(retry.Due(At(30 * 60), true, false, true));
        }

        [Fact]
        public void AClockSetBackDoesNotStopIt()
        {
            var retry = new SteamRetry(Start, online: true, tokenUsable: true);
            Assert.True(retry.Due(At(-86400), true, true, false));
        }

        [Fact]
        public void OnlySteamsOwnRefusalCountsAsExpired()
        {
            Assert.Equal(SteamWaitReason.GameCloses, SteamWait.Reason(linked: true, tokenUsable: false, SteamSignInState.Unknown));
            Assert.Equal(SteamWaitReason.SignInExpired, SteamWait.Reason(true, false, SteamSignInState.Expired));
            Assert.Equal(SteamWaitReason.NotSignedIn, SteamWait.Reason(false, false, SteamSignInState.Unknown));
            Assert.Equal(SteamWaitReason.GameCloses, SteamWait.Reason(true, true, SteamSignInState.SignedIn));
            Assert.True(SteamWait.NeedsSignIn(SteamWaitReason.SignInExpired));
            Assert.True(SteamWait.NeedsSignIn(SteamWaitReason.NotSignedIn));
            Assert.False(SteamWait.NeedsSignIn(SteamWaitReason.HeldBySteam));
            Assert.False(SteamWait.NeedsSignIn(SteamWaitReason.GameCloses));
        }
    }

    public sealed class SteamHoldTests
    {
        private static readonly DateTime Start = new(2026, 12, 22, 11, 0, 0, DateTimeKind.Utc);
        private static DateTime At(double seconds) => Start.AddSeconds(seconds);

        [Fact]
        public void HeldOnceNothingHasComeInForAWhileWithAGameRunning()
        {
            var hold = new SteamHold();
            Assert.False(hold.Held(At(0), true, true, true, 0));
            Assert.False(hold.Held(At(44), true, true, true, 0));
            Assert.True(hold.Held(At(45), true, true, true, 0));
            Assert.False(hold.Held(At(50), true, true, true, 1000)); // it went on
            Assert.False(hold.Held(At(94), true, true, true, 1000));
            Assert.True(hold.Held(At(95), true, true, true, 1000));
            hold.Rest(); // Steam was asked to go on
            Assert.False(hold.Held(At(96), true, true, true, 1000));
            Assert.False(hold.Held(At(140), true, true, true, 1000));
            Assert.True(hold.Held(At(141), true, true, true, 1000));
        }

        [Fact]
        public void NoGameNoNetworkOrNothingLeftToDownloadIsNotSteamHoldingIt()
        {
            foreach (var (game, online, waiting) in new[] { (false, true, true), (true, false, true), (true, true, false) })
            {
                var hold = new SteamHold();
                hold.Held(At(0), true, true, true, 0);
                Assert.False(hold.Held(At(60), game, online, waiting, 0));
                Assert.False(hold.Held(At(61), true, true, true, 0)); // starts over
            }
        }
    }

    public sealed class SteamSilenceTests
    {
        private static readonly DateTime Start = new(2026, 12, 23, 23, 41, 24, DateTimeKind.Utc);
        private static DateTime At(double seconds) => Start.AddSeconds(seconds);

        [Fact]
        public void TwoMissedAnswersMinutesApartAreNotSteamHoldingADownload()
        {
            // A Legion Go 2 in download mode, 23 December: Steam downloaded all along with three games suspended, and two
            // of its answers didn't come, four minutes apart. The second put the device to sleep at 48 %.
            var silence = new SteamSilence();
            silence.Heard();
            Assert.True(silence.Brief(At(0)));
            Assert.False(silence.Held(At(0), true, true, false, 0));
            silence.Heard();
            Assert.True(silence.Brief(At(246)));
            Assert.False(silence.Held(At(246), true, true, false, 0));
        }

        [Fact]
        public void ADownloadSteamNeverGaveFiguresForWaitsAfterAWhile()
        {
            var silence = new SteamSilence();
            Assert.False(silence.Brief(At(0)));
            Assert.False(silence.Held(At(0), true, true, false, 0));
            Assert.False(silence.Held(At(44), true, true, false, 0));
            Assert.True(silence.Held(At(45), true, true, false, 0));
        }

        [Fact]
        public void ALongSilenceOnlyCountsWhileSteamWritesNextToNothing()
        {
            var busy = new SteamSilence();
            var idle = new SteamSilence();
            busy.Heard();
            idle.Heard();
            for (int minute = 0; minute < 10; minute++)
            {
                Assert.False(busy.Held(At(minute * 60), true, true, false, minute * 30_000_000L));
                Assert.False(idle.Held(At(minute * 60), true, true, false, minute * 100_000L));
            }
            Assert.False(busy.Held(At(600), true, true, false, 300_000_000));
            Assert.True(idle.Held(At(600), true, true, false, 1_000_000));
            Assert.True(idle.Brief(At(0)));
            Assert.False(idle.Brief(At(60)));
        }

        [Fact]
        public void AnswersThatStopForGoodDontKeepTheDeviceUpOnceTheDownloadBegan()
        {
            var silence = new SteamSilence();
            silence.Heard();
            Assert.False(silence.Held(At(0), true, true, true, 0));
            Assert.False(silence.Held(At(599), true, true, true, 0));
            Assert.True(silence.Held(At(600), true, true, true, 0));
        }

        [Fact]
        public void NoGameNoNetworkOrADownloadThatBeganIsNotSteamHoldingIt()
        {
            foreach (var (game, online, begun) in new[] { (false, true, false), (true, false, false), (true, true, true) })
            {
                var silence = new SteamSilence();
                silence.Held(At(0), true, true, false, 0);
                Assert.False(silence.Held(At(60), game, online, begun, 0));
                Assert.False(silence.Held(At(61), true, true, false, 0)); // starts over
            }
        }
    }

    public sealed class SteamNudgeTests
    {
        private static readonly DateTime Start = new(2026, 12, 23, 23, 0, 0, DateTimeKind.Utc);
        private const ulong MB = 1_000_000;

        [Fact]
        public void AQuestionThatDidntReachSteamIsAskedAgainAFewTimes()
        {
            var nudge = new SteamNudge();
            for (int i = 0; i < 3; i++)
            {
                Assert.True(nudge.Due(1, 100, downloadMode: true));
                nudge.Asked(reached: false);
            }
            Assert.False(nudge.Due(1, 100, downloadMode: true));
        }

        [Fact]
        public void SteamIsAskedOnceForAGameWhileThePlayerIsThere()
        {
            var nudge = new SteamNudge();
            Assert.True(nudge.Due(1, 100, downloadMode: false));
            nudge.Asked(reached: true);
            Assert.False(nudge.Due(1, 100, downloadMode: false));
            Assert.False(nudge.Due(1, 900 * MB, downloadMode: false)); // it went on and stopped again: the player may have paused it
            Assert.True(nudge.Due(2, 900 * MB, downloadMode: false));
        }

        [Fact]
        public void InDownloadModeItIsAskedAgainOnlyOnceAGoodPartCameIn()
        {
            var nudge = new SteamNudge();
            Assert.True(nudge.Due(1, 100 * MB, downloadMode: true));
            nudge.Asked(reached: true);
            Assert.False(nudge.Due(1, 100 * MB, downloadMode: true)); // asking didn't help: the device may sleep
            Assert.False(nudge.Due(1, 101 * MB, downloadMode: true)); // nor does a trickle
            Assert.True(nudge.Due(1, 120 * MB, downloadMode: true));
        }

        [Fact]
        public void AfterASleepItIsAskedAgain()
        {
            var nudge = new SteamNudge();
            nudge.Look(Start);
            Assert.True(nudge.Due(1, 100, downloadMode: false));
            nudge.Asked(reached: true);
            nudge.Look(Start.AddSeconds(20));
            Assert.False(nudge.Due(1, 100, downloadMode: false));
            nudge.Look(Start.AddHours(9));
            Assert.True(nudge.Due(1, 100, downloadMode: false));
        }
    }

    public sealed class SteamPauseTests
    {
        private static readonly DateTime Start = new(2026, 12, 22, 11, 0, 0, DateTimeKind.Utc);
        private static DateTime At(double seconds) => Start.AddSeconds(seconds);

        [Fact]
        public void PausedForAWhileWithNoGameIsThePlayersAndStaysSoInAGame()
        {
            var pause = new SteamPause();
            Assert.False(pause.ByPlayer(At(0), true, false));
            Assert.True(pause.ByPlayer(At(20), true, false));
            Assert.True(pause.ByPlayer(At(100), true, true));
            Assert.False(pause.ByPlayer(At(105), false, true));
        }

        [Fact]
        public void PausedAroundALaunchIsSteams()
        {
            var pause = new SteamPause();
            Assert.False(pause.ByPlayer(At(0), true, false));
            Assert.False(pause.ByPlayer(At(5), true, true));
            Assert.False(pause.ByPlayer(At(300), true, true));
            Assert.False(pause.ByPlayer(At(305), true, false)); // the game has just closed
        }
    }

    public sealed class SteamWaitingManifestTests
    {
        private const string Ours = """
            "AppState"
            {
                "appid"		"814380"
                "name"		"Sekiro: Shadows Die Twice"
                "StateFlags"		"1026"
                "LastUpdated"		"0"
                "SizeOnDisk"		"0"
                "buildid"		"0"
                "BytesToDownload"		"0"
                "BytesDownloaded"		"0"
            }
            """;

        private static string With(string key, string value) => Ours.Replace($"\"{key}\"\t\t\"{(key == "StateFlags" ? "1026" : "0")}\"", $"\"{key}\"\t\t\"{value}\"");

        [Fact]
        public void OurOwnManifestIsADownloadStillToBeStarted()
        {
            Assert.Equal(("814380", "Sekiro: Shadows Die Twice"), SteamRemoteData.WaitingInstall(Ours));
            Assert.Null(SteamRemoteData.WaitingInstall(With("buildid", "9")));
            Assert.Null(SteamRemoteData.WaitingInstall(With("StateFlags", "4")));
            Assert.Null(SteamRemoteData.WaitingInstall(null));
            Assert.Null(SteamRemoteData.WaitingInstall(""));
            // One the player queued in Steam itself: the same values, and more than Scarlett writes.
            Assert.Null(SteamRemoteData.WaitingInstall(Ours.Replace("\"buildid\"", "\"LastOwner\"\t\t\"76561190000000000\"\n\"buildid\"")));
        }

        [Fact]
        public void SteamHasItOnlyWhenTheManifestIsNewAndNotOurs()
        {
            Assert.False(SteamRemoteData.TakenWhileWaiting(Ours, null, "814380"));
            Assert.False(SteamRemoteData.TakenWhileWaiting(Ours, Ours, "814380"));
            Assert.False(SteamRemoteData.TakenWhileWaiting(null, Ours, "814380"));
            Assert.False(SteamRemoteData.TakenWhileWaiting("", Ours, "814380"));
            Assert.True(SteamRemoteData.TakenWhileWaiting(With("BytesToDownload", "12000000"), Ours, "814380"));
            string stopped = With("StateFlags", "512");
            Assert.False(SteamRemoteData.TakenWhileWaiting(stopped, stopped, "814380")); // there before, and still the same
        }

        [Theory]
        [InlineData("4", true)]
        [InlineData("6", true)]     // installed, an update due: canceling must never take this manifest away
        [InlineData("1030", true)]
        [InlineData("1026", false)]
        [InlineData("512", false)]
        public void InstalledIsABitNotTheWholeValue(string flags, bool installed) =>
            Assert.Equal(installed, SteamRemoteData.IsInstalled(With("StateFlags", flags)));
    }
}
