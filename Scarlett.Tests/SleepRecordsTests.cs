using Scarlett.Services.Sleep;
using System;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>What is read back after a sleep: Windows' own record of the wake, and the history file with damaged entries in it.</summary>
    public sealed class SleepRecordsTests
    {
        [Fact]
        public void AWakeWithoutAReasonIsNotJudgedByAnOlderOne()
        {
            const string unknown = "<Event xmlns='x'><System><EventID>507</EventID></System><EventData></EventData></Event>";
            const string button = "<Event xmlns='x'><System><EventID>507</EventID></System><EventData><Data Name='Reason'>1</Data></EventData></Event>";
            // "Don't know", not the button of an earlier wake: what to do then is up to the caller.
            Assert.Null(SleepEvidence.WakeByPowerButton(unknown + button));
        }

        [Fact]
        public void WindowsIsAskedForTheLatestWakeOnlyAndForBothKinds()
        {
            string arguments = SleepEvidence.WakeQueryArguments(new DateTime(2026, 12, 6, 20, 15, 30, DateTimeKind.Utc));
            Assert.Contains("/rd:true", arguments); // newest first: without it the answer is the first wake of the night
            Assert.Contains("/c:1 ", arguments);
            Assert.Contains("EventID=507 or EventID=107", arguments); // out of standby, and back from hibernate
        }

        [Fact]
        public void OneDamagedEntryDoesNotForgetTheOtherSleeps()
        {
            string path = Path.Combine(Path.GetTempPath(), "scarlett-tests-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(path, """
                    {"sleeps":[
                      {"start":"nonsense","minutes":5},
                      {"start":"2026-12-01T22:30:00","minutes":-3},
                      7,
                      {"start":"2026-12-02T22:30:00","minutes":45.5,"onBattery":true}
                    ]}
                    """);
                var sleep = Assert.Single(new SleepHistoryFile(path).Load());
                Assert.Equal(new DateTime(2026, 12, 2, 22, 30, 0), sleep.Start);
                Assert.Equal(45.5, sleep.Minutes);
                Assert.True(sleep.OnBattery);
                // What an entry doesn't say is not made up: no charge at the end, no hibernate.
                Assert.False(sleep.WokeOnBattery);
                Assert.Null(sleep.EndPercent);
                Assert.False(sleep.Hibernated);
            }
            finally { File.Delete(path); }
        }
    }
}
