using Scarlett.Services;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The player's files through saves cut short, damage and other programs' locks (<see cref="SafeFile"/>). The locks
    /// are Windows' own: elsewhere a file held open can still be replaced, so those tests only run there.
    /// </summary>
    public sealed class SafeFileTests : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("scarlett-safe-file-").FullName;
        private string File_ => Path.Combine(_root, "settings.json");
        private string Backup => File_ + SafeFile.BackupSuffix;
        private string Damaged => File_ + SafeFile.DamagedSuffix;

        public void Dispose()
        {
            SafeFile.Flush();
            try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
        }

        private static string Json(int value) => $"[{value}]";
        private int? Read() => SafeFile.Read(File_, text => JsonSerializer.Deserialize<int[]>(text))?[0];
        private void Save(int value) { SafeFile.Write(File_, Json(value)); SafeFile.Flush(); }

        [Fact]
        public void NothingYetIsNullAndLeavesNoFiles()
        {
            Assert.Null(Read());
            Assert.Empty(Directory.GetFiles(_root));
        }

        [Fact]
        public void ASaveKeepsTheVersionBeforeIt()
        {
            Save(1);
            Assert.False(File.Exists(Backup));
            Save(2);
            Save(3);
            Assert.Equal(3, Read());
            Assert.Equal(Json(2), File.ReadAllText(Backup));
            Assert.False(File.Exists(File_ + SafeFile.TemporarySuffix));
        }

        [Theory]
        [InlineData("")]
        [InlineData("[2")]
        [InlineData("null")]
        [InlineData("\0\0\0\0\0\0\0\0")]
        public void ADamagedFileIsSetAsideAndTheBackupUsed(string damage)
        {
            Save(1);
            Save(2);
            File.WriteAllText(File_, damage);

            Assert.Equal(1, Read());
            Assert.Equal(damage, File.ReadAllText(Damaged));

            // The next save must not put anything damaged in the backup's place, and reads go on working.
            Save(3);
            Assert.Equal(Json(1), File.ReadAllText(Backup));
            Assert.Equal(3, Read());
        }

        [Fact]
        public void ADamagedFileWithoutABackupIsKeptAsideWhenDefaultsAreSaved()
        {
            File.WriteAllText(File_, "[7, 8");
            Assert.Null(Read());
            Save(1);
            Assert.Equal(1, Read());
            Assert.Equal("[7, 8", File.ReadAllText(Damaged));
        }

        [Fact]
        public void BothDamagedIsNull()
        {
            File.WriteAllText(File_, "");
            File.WriteAllText(Backup, "\0\0");
            Assert.Null(Read());
            Assert.True(File.Exists(Damaged));
        }

        [Fact]
        public void AMissingFileWithABackupUsesTheBackup()
        {
            // Windows can stop between moving the old file away and the new one in.
            Save(1);
            Save(2);
            File.Delete(File_);
            Assert.Equal(1, Read());
        }

        [Fact]
        public void ASaveCutShortBeforeTheSwapChangesNothing()
        {
            Save(1);
            File.WriteAllText(File_ + SafeFile.TemporarySuffix, "[2");
            Assert.Equal(1, Read());
            Save(3);
            Assert.Equal(3, Read());
        }

        [Fact]
        public void AReadSeesASaveStillWaiting()
        {
            for (int i = 0; i < 50; i++)
            {
                SafeFile.Write(File_, Json(i));
                Assert.Equal(i, Read());
            }
        }

        [Fact]
        public void SavesFromManyThreadsLeaveAWholeFile()
        {
            Parallel.For(0, 200, i => SafeFile.Write(File_, Json(i)));
            SafeFile.Write(File_, Json(1000));
            SafeFile.Flush();
            Assert.Equal(Json(1000), File.ReadAllText(File_));
        }

        [Fact]
        public void ASaveThatCannotBeWrittenKeepsTheOldFile()
        {
            Save(1);
            Directory.CreateDirectory(File_ + SafeFile.TemporarySuffix); // nothing can be written beside it
            Save(2);
            Assert.Equal(1, Read());
        }

        [Fact]
        public async Task AFileHeldForAMomentIsStillRead()
        {
            if (!OperatingSystem.IsWindows()) return;
            Save(1);
            var held = new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.None);
            var release = Task.Run(() => { Thread.Sleep(200); held.Dispose(); });
            Assert.Equal(1, Read());
            await release;
        }

        [Fact]
        public void AFileHeldThroughoutIsNeverSavedOver()
        {
            if (!OperatingSystem.IsWindows()) return;
            Save(1);
            using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.Null(Read());
            Save(2); // defaults, after the lock is gone
            Assert.Equal(Json(1), File.ReadAllText(File_));
            Assert.Equal(1, Read());
            Save(3); // read since: saves count again
            Assert.Equal(3, Read());
        }

        [Fact]
        public void AFileHeldThroughoutWithABackupUsesTheBackup()
        {
            if (!OperatingSystem.IsWindows()) return;
            Save(1);
            Save(2);
            using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.Equal(1, Read());
            Assert.False(File.Exists(Damaged));
            // Still held when the first save comes: not saved, and the newer file stays.
            using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) Save(3);
            Assert.Equal(Json(2), File.ReadAllText(File_));
            Save(4);
            Assert.Equal(Json(2), File.ReadAllText(File_ + SafeFile.UnreadSuffix));
            Assert.Equal(Json(1), File.ReadAllText(Backup));
            Assert.Equal(4, Read());
        }

        [Fact]
        public void NothingIsWrittenInPlaceWithoutACopy()
        {
            if (!OperatingSystem.IsWindows()) return;
            Save(1);
            Save(2);
            using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (new FileStream(Backup, FileMode.Open, FileAccess.Read, FileShare.None))
                Save(3);
            Assert.Equal(Json(2), File.ReadAllText(File_));
            Assert.Equal(Json(1), File.ReadAllText(Backup));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ADamagedFileThatCannotBeMovedNeverBecomesTheBackup(bool heldAtTheSaveToo)
        {
            if (!OperatingSystem.IsWindows()) return;
            Save(1);
            Save(2);
            File.WriteAllText(File_, "[2");
            using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                Assert.Equal(1, Read());
                if (heldAtTheSaveToo) Save(3);
            }
            if (!heldAtTheSaveToo) Save(3);
            Assert.Equal(Json(3), File.ReadAllText(File_));
            Assert.Equal(Json(1), File.ReadAllText(Backup));
            Assert.Equal(!heldAtTheSaveToo, File.Exists(Damaged));
            Save(4); // whole again: it is the backup from now on
            Assert.Equal(Json(3), File.ReadAllText(Backup));
        }

        [Theory]
        [InlineData(0x80070020, true)]  // sharing violation
        [InlineData(0x80070021, true)]  // lock violation
        [InlineData(0x80070497, true)]  // File.Replace: the old file is held
        [InlineData(0x80070070, false)] // disk full
        [InlineData(0x80070027, false)] // disk full, as older drivers say it
        [InlineData(0x80070002, false)] // no such file
        public void OnlyAHeldFileIsTriedAgain(uint result, bool again) =>
            Assert.Equal(again, SafeFile.IsHeld(new IOException("", unchecked((int)result))));

        [Fact]
        public void AccessDeniedIsTriedAgain() => Assert.True(SafeFile.IsHeld(new UnauthorizedAccessException()));

        [Fact]
        public void ASaveWithItsBackupLeavesNothingOfTheVersionBefore()
        {
            Save(1);
            Save(2);
            SafeFile.WriteWithBackup(File_, Json(3));
            Assert.Equal(Json(3), File.ReadAllText(File_));
            Assert.Equal(Json(3), File.ReadAllText(Backup));
            Assert.Equal(2, Directory.GetFiles(_root).Length);
        }

        [Fact]
        public void AFileThatCannotBeReplacedIsWrittenInPlaceWithACopy()
        {
            if (!OperatingSystem.IsWindows()) return;
            Save(1);
            Save(2);
            using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) Save(3);
            Assert.Equal(3, Read());
            Assert.Equal(Json(2), File.ReadAllText(Backup));
            Assert.False(File.Exists(File_ + SafeFile.TemporarySuffix));
        }

        [Fact]
        public void AHeldBackupDoesNotStopASave()
        {
            if (!OperatingSystem.IsWindows()) return;
            Save(1);
            Save(2);
            using (new FileStream(Backup, FileMode.Open, FileAccess.Read, FileShare.None)) Save(3);
            Assert.Equal(3, Read());
        }
    }
}
