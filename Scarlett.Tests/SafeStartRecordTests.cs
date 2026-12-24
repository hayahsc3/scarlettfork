using Scarlett.Services;
using System;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Whole runs of Scarlett, crashing and closing, on SafeStart's two files: when the loop breaker holds the in-game work back.</summary>
    public sealed class SafeStartRecordTests : IDisposable
    {
        private const string Own = @"C:\Program Files\WindowsApps\Scarlett_0.2.8.0_x64__abc\Scarlett.exe", Windows = @"C:\WINDOWS";
        private const string Silksong = @"C:\XboxGames\Silksong\Content\Silksong.exe", Hades = @"C:\Games\Hades\Hades.exe";

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "scarlett-safestart-" + Guid.NewGuid().ToString("N"));
        private DateTime _now = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);

        public SafeStartRecordTests() => Directory.CreateDirectory(_folder);

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        private SafeStartRecord Record => new(_folder);
        private string Marker => Path.Combine(_folder, "run-marker");
        private string List => Path.Combine(_folder, "unclean-starts.json");

        /// <summary>Scarlett starts <paramref name="after"/> minutes later with this program in front. It ends uncleanly unless Close follows.</summary>
        private SafeStartFound Start(string? front, double after = 1, string version = "0.2.8.0")
        {
            _now += TimeSpan.FromMinutes(after);
            return Record.Begin(4242, version, () => _now, () => (front, front == null ? 0 : 3100), Own, Windows);
        }

        private void Close() => Record.End();

        [Fact]
        public void TheSecondCrashBehindTheSameGameIsASafeStart()
        {
            Assert.False(Start(Silksong).Decision.On, "the very first start is held back");
            Assert.False(Start(Silksong).Decision.On, "one crash is enough to hold the in-game work back");
            var third = Start(Silksong);
            Assert.True(third.Decision.On, "Scarlett keeps crashing behind the game and nothing breaks the loop");
            Assert.Equal(2, third.Decision.Count);
            Assert.Equal((Silksong, 3100), (third.Program, third.Pid)); // what the lift waits for
            Assert.True(Start(Silksong).Decision.On, "the loop goes on after a safe start that crashed too");
        }

        [Fact]
        public void ACleanExitInBetweenStartsTheCountOver()
        {
            Start(Silksong);
            Start(Silksong); // one crash
            Close();
            Assert.False(Start(Silksong).Decision.On, "a start after a clean exit counts as a crash");
            Assert.False(Start(Silksong).Decision.On, "a crash from before the clean exit still counts");
        }

        [Fact]
        public void ClosingTwiceOrWithoutFilesIsNoError()
        {
            Close();
            Start(null);
            Close();
            Close();
            Assert.Empty(Directory.GetFiles(_folder));
        }

        [Fact]
        public void CrashesFarApartAreNotALoop()
        {
            Start(Silksong);
            Start(Silksong);
            Assert.False(Start(Silksong, after: 6).Decision.On);
            Assert.True(Start(Silksong, after: 4).Decision.On);
        }

        [Fact]
        public void CrashesBehindDifferentGamesOrNoneAreNotALoop()
        {
            Start(null);
            Assert.False(Start(Silksong).Decision.On);
            Assert.False(Start(Hades).Decision.On);
            Assert.False(Start(Own).Decision.On);
            Assert.False(Start(@"C:\Windows\explorer.exe").Decision.On);
            // The first game again, four minutes after its crash.
            Assert.True(Start(Silksong).Decision.On);
        }

        [Fact]
        public void AnUpdateIsNoCrashAndForgetsTheOnesBefore()
        {
            Start(Silksong);
            Start(Silksong); // one crash on the old version
            Assert.False(Start(Silksong, version: "0.2.9.0").Decision.On, "installing an update counts as a crash");
            Assert.False(File.Exists(List));
            Assert.False(Start(Silksong, version: "0.2.9.0").Decision.On, "the old version's crash counts against the new one");
            Assert.True(Start(Silksong, version: "0.2.9.0").Decision.On);
        }

        [Fact]
        public void ARunEndedWhileWritingItsFilesStillCounts()
        {
            Start(Silksong);
            File.WriteAllText(Marker, "{\"pid\":42"); // cut short
            Assert.False(Start(Silksong).Decision.On);
            File.WriteAllText(List, "[{\"at\":"); // the list is lost, this crash isn't
            File.WriteAllText(Marker, "");
            Assert.False(Start(Silksong).Decision.On);
            Assert.True(Start(Silksong).Decision.On);
        }

        [Fact]
        public void TheProgramInFrontIsOnlyLookedAtAfterACrash()
        {
            var found = Record.Begin(4242, "0.2.8.0", () => _now, () => throw new InvalidOperationException("looked"), Own, Windows);
            Assert.Equal(SafeStartFound.Nothing, found);
        }

        [Fact]
        public void AListThatCannotBeWrittenStillNamesTheGameAndHoldsNothingBack()
        {
            Start(Silksong);
            Directory.CreateDirectory(List); // a folder in its place: writing the file fails
            var record = Record;
            Assert.ThrowsAny<Exception>(() => record.Begin(4242, "0.2.8.0", () => _now, () => (Silksong, 3100), Own, Windows));
            Assert.Equal((Silksong, 3100, Silksong.ToLowerInvariant()), (record.Found.Program, record.Found.Pid, record.Found.Game));
            Assert.False(record.Found.Decision.On);
        }

        [Fact]
        public void ARunThatDiesLookingAtTheGameIsStillCaught()
        {
            Start(Silksong);
            Close();
            Record.Begin(4242, "0.2.8.0", () => _now, () => (null, 0), Own, Windows);
            Assert.True(File.Exists(Marker), "the run left no marker: its crash would go unseen");
            File.WriteAllText(Marker, "an older run's");
            Assert.ThrowsAny<Exception>(() => Record.Begin(77, "0.2.8.0", () => _now, () => throw new InvalidOperationException("died here"), Own, Windows));
            Assert.Contains("77", File.ReadAllText(Marker)); // this run's own marker was down first
        }
    }
}
