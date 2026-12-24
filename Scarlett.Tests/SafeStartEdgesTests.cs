using Scarlett.Services;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Safe start where its everyday tests (SafeStartRulesTests) don't look: a clock set back, and folders named almost like Windows'.</summary>
    public sealed class SafeStartEdgesTests
    {
        private const string Game = @"c:\games\hades\hades.exe", Own = @"C:\Program Files\WindowsApps\Scarlett\Scarlett.exe";
        private static readonly DateTime Now = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void CrashesFromBeforeTheClockWasSetBackDoNotCount()
        {
            // Written an hour ahead: they would count as "within five minutes" until the clock catches up.
            var starts = new[] { new UncleanStart(Now, Game), new UncleanStart(Now.AddMinutes(59), Game), new UncleanStart(Now.AddMinutes(60), Game) };
            var decision = SafeStartRules.Decide(starts, Now, Game);
            Assert.False(decision.On, "one crash is enough to hold the in-game work back");
            Assert.Equal(1, decision.Count);
            Assert.Equal(1, SafeStartRules.Recent(starts, Now));
        }

        [Theory]
        [InlineData(@"C:\Windows Games\Hades\Hades.exe", @"c:\windows games\hades\hades.exe")]
        [InlineData(@"C:\WindowsGames\Hades.exe", @"c:\windowsgames\hades.exe")]
        public void AGameInAFolderNamedLikeWindowsIsStillAGame(string program, string key)
        {
            Assert.Equal(key, SafeStartRules.GameKey(program, Own, @"C:\Windows"));
            Assert.Equal(key, SafeStartRules.GameKey(program, Own, @"C:\Windows\"));
        }
    }
}
