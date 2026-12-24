using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using Frozen = Scarlett.Services.Sleep.SuspendCatchNote.Frozen;

namespace Scarlett.Tests
{
    /// <summary>
    /// Scarlett ended while games were frozen for a sleep Windows started, before they were in Quick Resume: the next start
    /// lets them go, and never touches another process.
    /// </summary>
    public sealed class SuspendCatchNoteTests : IDisposable
    {
        private const long Start = 639_000_000_000_000_000;
        private const string Game = @"C:\Games\Game\game.exe";

        private readonly string _path = Path.Combine(Path.GetTempPath(), "scarlett-note-" + Guid.NewGuid().ToString("N") + ".json");

        public void Dispose() => File.Delete(_path);

        [Fact]
        public void TheNextRunReadsWhatWasFrozen()
        {
            var frozen = new[] { new Frozen(5, Start, Game), new Frozen(6, Start + 1, null) };
            new SuspendCatchNote(_path).Write(frozen);
            var next = new SuspendCatchNote(_path);
            Assert.Equal(frozen, next.Read()!);
            next.Delete();
            Assert.Null(next.Read());
        }

        [Theory]
        [InlineData("[{\"pid\":")]
        [InlineData("[{\"pid\":5}]")]
        [InlineData("{}")]
        public void AHalfWrittenNoteNamesNothing(string text)
        {
            File.WriteAllText(_path, text);
            Assert.Empty(new SuspendCatchNote(_path).Read()!);
        }

        [Theory]
        [InlineData(Start, Game, Start, Game, true)]
        [InlineData(Start, Game, Start, @"c:\games\game\GAME.exe", true)]
        [InlineData(Start, Game, 0L, null, false)]                                 // it has ended
        [InlineData(Start, Game, Start + 20_000_000, Game, false)]                 // the game was started again, with the same ID
        [InlineData(Start, Game, Start, @"C:\Windows\explorer.exe", false)]
        [InlineData(Start, Game, Start, null, false)]
        [InlineData(Start, null, Start, Game, false)]                              // not known what it was
        [InlineData(0L, Game, Start, Game, false)]
        public void OnlyTheSameProcessIsLetGo(long notedStart, string? notedProgram, long start, string? program, bool letGo) =>
            Assert.Equal(letGo, SuspendCatchNote.LeftFrozen(new[] { new Frozen(5, notedStart, notedProgram) }, new HashSet<int>(), _ => start, _ => program).Count == 1);

        [Fact]
        public void AGameThatWasListedAfterAllStaysSuspended()
        {
            var noted = new[] { new Frozen(5, Start, Game), new Frozen(6, Start, Game) };
            var left = SuspendCatchNote.LeftFrozen(noted, new HashSet<int> { 5 }, _ => Start, _ => Game);
            Assert.Equal(new[] { 6 }, left.Select(p => p.Pid));
        }
    }
}
