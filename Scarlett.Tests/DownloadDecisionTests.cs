using Scarlett.Services.Downloads;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LegendaryLaunchCheckTests
    {
        [Theory]
        [InlineData(0, "", null)]
        // It has started the game: what it logged on the way doesn't matter.
        [InlineData(0, "[cli] WARNING: Login failed once, trying again", null)]
        [InlineData(1, "[cli] INFO: Logging in...\n[cli] INFO: Checking for updates...\n[cli] ERROR: Game is out of date, please update or launch with update check skipping!", LegendaryRefusal.OutOfDate)]
        [InlineData(1, "[cli] INFO: Logging in...\n[cli] ERROR: Login failed, cannot continue!", LegendaryRefusal.SignIn)]
        [InlineData(1, "Traceback (most recent call last):\n  File \"legendary\\core.py\", line 218, in _login\nValueError: No saved credentials", LegendaryRefusal.SignIn)]
        [InlineData(1, "[cli] ERROR: Game Salt is not currently installed!", LegendaryRefusal.Other)]
        [InlineData(1, null, LegendaryRefusal.Other)]
        internal void WhyAGameDidntStart(int code, string? output, LegendaryRefusal? expected) =>
            Assert.Equal(expected, LegendaryLaunchCheck.Read(code, output));
    }

    public sealed class LegendaryInstallCheckTests
    {
        private const string App = "Catnip";
        private const string Lock = "[cli] CRITICAL: Failed to acquire installed data lock, only one instance of Legendary may install/import/move applications at a time.";
        private static readonly Func<string, bool> Exists = _ => true, Missing = _ => false;

        private static string Installed(string app, string path) =>
            $$"""{ "{{app}}": { "app_name": "{{app}}", "title": "Borderlands 3", "install_path": "{{path.Replace("\\", "\\\\")}}" } }""";

        [Fact]
        public void ARealInstallIsSuccess() =>
            Assert.Null(LegendaryInstallCheck.Failure(0, "Finished installation process", "", Installed(App, @"C:\Games\Epic\Borderlands3"), App, Exists));

        [Fact]
        public void AnUpdateWhoseDownloaderFailedIsntDoneThoughTheGameIsInstalled() =>
            Assert.Equal(LegendaryInstallCheck.NotInstalledMessage, LegendaryInstallCheck.Failure(0, "",
                "[cli] INFO: Installation failed after 3.10 seconds.\n[cli] WARNING: The following exception occurred while waiting for the downloader to finish: OSError().",
                Installed(App, @"C:\Games\Epic\Borderlands3"), App, Exists));

        [Fact]
        public void TheLockIsReportedAsAnotherDownloadEvenWithExitCodeZero()
        {
            Assert.Equal(LegendaryInstallCheck.LockMessage, LegendaryInstallCheck.Failure(0, "", Lock, null, App, Exists));
            Assert.Equal(LegendaryInstallCheck.LockMessage, LegendaryInstallCheck.Failure(0, Lock, "", null, App, Exists));
            Assert.Equal(LegendaryInstallCheck.LockMessage, LegendaryInstallCheck.Failure(1, "", Lock, null, App, Exists));
        }

        [Fact]
        public void TheLockWinsEvenIfAnOlderInstallIsListed() =>
            Assert.Equal(LegendaryInstallCheck.LockMessage, LegendaryInstallCheck.Failure(0, "", Lock, Installed(App, @"C:\Games\Epic\B3"), App, Exists));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("{}")]
        [InlineData("not json")]
        [InlineData("[]")]
        public void ExitCodeZeroWithoutTheGameInstalledFails(string? installed) =>
            Assert.Equal(LegendaryInstallCheck.NotInstalledMessage, LegendaryInstallCheck.Failure(0, "", "", installed, App, Exists));

        [Fact]
        public void AnotherGameInstalledIsNotThisOne() =>
            Assert.Equal(LegendaryInstallCheck.NotInstalledMessage, LegendaryInstallCheck.Failure(0, "", "", Installed("Sugar", @"C:\Games\Epic\Hades"), App, Exists));

        [Fact]
        public void AListedGameWhoseFolderIsGoneFails() =>
            Assert.Equal(LegendaryInstallCheck.NotInstalledMessage, LegendaryInstallCheck.Failure(0, "", "", Installed(App, @"C:\Games\Epic\Borderlands3"), App, Missing));

        [Fact]
        public void LegendaryKnowsAGameItHasEvenWithItsFolderGone() =>
            Assert.True(LegendaryInstallCheck.Knows(Installed(App, @"C:\Games\Epic\Borderlands3"), App));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("{}")]
        [InlineData("not json")]
        [InlineData("[]")]
        public void LegendaryDoesntKnowAGameMissingFromItsRecord(string? installed) =>
            Assert.False(LegendaryInstallCheck.Knows(installed, App));

        [Fact]
        public void LegendaryDoesntKnowAGameOnlyTheNewLauncherHas() =>
            Assert.False(LegendaryInstallCheck.Knows(Installed("Sugar", @"C:\Games\Epic\Hades"), App));

        [Fact]
        public void AnEmptyInstallPathFails() =>
            Assert.False(LegendaryInstallCheck.IsInstalled(Installed(App, ""), App, Exists));

        [Fact]
        public void ANonZeroExitShowsLegendarysLastLine()
        {
            Assert.Equal("[cli] ERROR: Something else went wrong", LegendaryInstallCheck.Failure(1, "out", "[cli] INFO: x\r\n[cli] ERROR: Something else went wrong\r\n\r\n", null, App, Exists));
            Assert.Equal("Legendary exited with 3", LegendaryInstallCheck.Failure(3, "", "", null, App, Exists));
        }

        [Fact]
        public void ADiskSpaceRefusalIsACleanSentence() => RegionalSettings.With("en-US", () =>
        {
            Assert.Equal("Not enough disk space", LegendaryInstallCheck.Failure(1, "out", "[cli] INFO: x\r\n[cli] ERROR: Not enough free disk space\r\n\r\n", null, App, Exists));
            Assert.Equal("Not enough disk space: needs about 45.7 GB, 1.2 GB free",
                LegendaryInstallCheck.Failure(1, " ! Failure: Not enough available disk space! 1.23 GiB < 45.67 GiB\n", "[cli] CRITICAL: Installation cannot proceed, exiting.", null, App, Exists));
            Assert.Equal("Not enough disk space: needs about 2 GB, 500 MB free",
                LegendaryInstallCheck.Failure(1, "", "[cli] CRITICAL: Not enough available disk space! 500.00 MiB < 2048.00 MiB", null, App, Exists));
        });

        // Legendary always writes a point; the player reads the number as their PC writes it.
        [Fact]
        public void TheSentenceWritesNumbersAsThePlayersPcDoes() => RegionalSettings.With("de-DE", () =>
            Assert.Equal("Not enough disk space: needs about 45,7 GB, 1,2 GB free",
                LegendaryInstallCheck.Failure(1, " ! Failure: Not enough available disk space! 1.23 GiB < 45.67 GiB\n", "", null, App, Exists)));

        [Fact]
        public void TheIgnoredSpaceWarningIsNotAFailureReason() =>
            Assert.Null(LegendaryInstallCheck.DiskSpace("[cli] WARNING: Potentially not enough available disk space! 1.00 GiB < 2.00 GiB", ""));

        [Fact]
        public void RecognisesTheLockLine()
        {
            Assert.True(LegendaryInstallCheck.IsLockMessage(Lock));
            Assert.False(LegendaryInstallCheck.IsLockMessage("[cli] INFO: Download size: 50 GiB"));
            Assert.False(LegendaryInstallCheck.IsLockMessage(null));
        }
    }

    public sealed class SteamWaitTests
    {
        [Fact]
        public void ShowsTheGameByName() => Assert.Equal("Starts when Haste closes", Status("Haste", false));

        [Fact]
        public void SaysWhenTheGameIsSuspended() => Assert.Equal("Starts when Haste closes (it is suspended)", Status("Haste", true));

        [Theory]
        [InlineData(null, false)]
        [InlineData("", true)]
        [InlineData("  ", false)]
        public void FallsBackWhenTheNameIsUnknown(string? name, bool suspended) =>
            Assert.Equal("Starts when your game closes", Status(name, suspended));

        private static string Status(string? name, bool suspended, SteamWaitReason reason = SteamWaitReason.GameCloses) =>
            SteamWait.Status(name, suspended, reason, EnglishStrings.Get);

        [Fact]
        public void SaysWhenTheSignInIsWhatIsMissing()
        {
            Assert.Equal("Steam sign-in expired · Starts when Haste closes (it is suspended)", Status("Haste", true, SteamWaitReason.SignInExpired));
            Assert.Equal("Not signed in to Steam · Starts when your game closes", Status(null, false, SteamWaitReason.NotSignedIn));
            Assert.Equal("Steam is holding this until Haste closes", Status("Haste", true, SteamWaitReason.HeldBySteam));
            Assert.Equal("Queued in Steam", Status("Haste", true, SteamWaitReason.QueuedInSteam));
            Assert.Equal("Steam is holding this until your game closes", Status("", false, SteamWaitReason.HeldBySteam));
        }

        [Fact]
        public void ARunningAppIdWithoutSteamIsStale()
        {
            Assert.Equal(0, SteamWait.GameInTheWay(1796470, steamRunning: false));
            Assert.Equal(1796470, SteamWait.GameInTheWay(1796470, steamRunning: true));
            Assert.Equal(0, SteamWait.GameInTheWay(0, steamRunning: true));
        }
    }

    public sealed class DownloadFailureTests
    {
        [Fact]
        public void AnInstallersReasonIsKept()
        {
            Assert.Equal(DownloadFailure.DiskSpace, DownloadFailures.Classify(new InstallFailedException(DownloadFailure.DiskSpace, "Not enough disk space")));
            Assert.Equal(DownloadFailure.Other, DownloadFailures.Classify(new InstallFailedException(DownloadFailure.Other, "Steam stopped the download (Steam error 7)")));
        }

        [Theory]
        [InlineData(unchecked((int)0x80070070))]
        [InlineData(unchecked((int)0x80070027))]
        [InlineData(unchecked((int)0x80030070))]
        public void DiskFullErrorsFromWindowsAreDiskSpace(int hresult)
        {
            var io = new System.IO.IOException("There is not enough space on the disk.", hresult);
            Assert.Equal(DownloadFailure.DiskSpace, DownloadFailures.Classify(io));
            Assert.Equal(DownloadFailures.DiskSpaceMessage, DownloadFailures.MessageFor(io));
            Assert.Equal(DownloadFailure.DiskSpace, DownloadFailures.Classify(new InvalidOperationException("wrapped", io)));
            Assert.True(DownloadFailures.IsDiskFull(hresult));
        }

        [Theory]
        [InlineData(unchecked((int)0x80070008))] // ERROR_NOT_ENOUGH_MEMORY: not the disk
        [InlineData(unchecked((int)0x80072EE7))]
        [InlineData(0)]
        public void OtherErrorsAreNot(int hresult)
        {
            Assert.False(DownloadFailures.IsDiskFull(hresult));
            var ex = new System.Runtime.InteropServices.COMException("Store error", hresult);
            Assert.Equal(DownloadFailure.Other, DownloadFailures.Classify(ex));
            Assert.Equal("Store error", DownloadFailures.MessageFor(ex));
        }

        [Fact]
        public void NoHresultIsNotDiskFull() => Assert.False(DownloadFailures.IsDiskFull(null));

        [Fact]
        public void TheSentenceUsesWhicheverFiguresAreKnown() => RegionalSettings.With("en-US", () =>
        {
            const double GB = 1L << 30;
            Assert.Equal("Not enough disk space: needs about 42 GB, 12.5 GB free", DownloadFailures.DiskSpace(42 * GB, 12.5 * GB));
            Assert.Equal("Not enough disk space: needs about 42 GB", DownloadFailures.DiskSpace(42 * GB, null));
            Assert.Equal("Not enough disk space: 3 GB free", DownloadFailures.DiskSpace(0, 3 * GB));
            Assert.Equal("Not enough disk space", DownloadFailures.DiskSpace(null, null));
        });

        [Fact]
        public void SteamsDiskFullResultIsRecognised()
        {
            const string manifest = "\"AppState\"\n{\n\t\"appid\"\t\t\"10\"\n\t\"StateFlags\"\t\t\"1538\"\n\t\"UpdateResult\"\t\t\"12\"\n\t\"BytesToDownload\"\t\t\"1073741824\"\n}";
            Assert.Equal(SteamRemoteData.DiskFull, SteamRemoteData.SteamGaveUp(manifest));
            Assert.Equal(1UL << 30, SteamRemoteData.BytesNeeded(manifest));
        }
    }
}
