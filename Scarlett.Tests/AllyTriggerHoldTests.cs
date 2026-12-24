using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Devices;
using System.IO;
using System.Linq;
using Xunit;
using Reports = Scarlett.Services.Devices.AllyChipReports;

namespace Scarlett.Tests
{
    /// <summary>
    /// An Ally's triggers while they are kept from the game: written only then, never without somebody who brings them
    /// back, and themselves again by the next write whatever that is.
    /// </summary>
    public sealed class AllyTriggerHoldTests
    {
        private static readonly AllyChipWrites.PairMapping Typing = Reports.Triggers(0x7E, 0x70);
        private int _promises, _returns;
        private bool _promise = true;

        private AllyTriggerHold New() => new(() => { _promises++; return _promise; }, () => _returns++);

        [Fact]
        public void TriggersThatAreNeverHeldAreNeverWritten()
        {
            var hold = New();
            Assert.Null(hold.For(null));
            Assert.Null(hold.For(Reports.Triggers(0, 0))); // a plan without a trigger holds none
            Assert.False(hold.Away);
            Assert.Equal(0, _promises);
        }

        [Fact]
        public void WithNobodyToBringThemBackTheyAreNotHeld()
        {
            _promise = false;
            var hold = New();
            Assert.Null(hold.For(Typing));
            Assert.False(hold.Away);
        }

        [Fact]
        public void TheyAreAwayFromBeforeTheWriteUntilTheChipTookThemBack()
        {
            var hold = New();
            Assert.Equal(Typing, hold.For(Typing));
            Assert.True(hold.Away); // whether or not that write works
            hold.Taken(Typing);
            Assert.True(hold.Away);
            Assert.Equal(0, _returns);

            // Any ordinary write takes them back. One the chip refuses leaves them due.
            Assert.Equal(Reports.TriggersThemselves, hold.For(null));
            Assert.True(hold.Away);
            Assert.Equal(Reports.TriggersThemselves, hold.For(null));
            hold.Taken(Reports.TriggersThemselves);
            Assert.False(hold.Away);
            Assert.Equal(1, _returns);
            Assert.Null(hold.For(null));
        }

        [Fact]
        public void AwayAndNoLongerPromisedTheyComeBack()
        {
            var hold = New();
            hold.For(Typing);
            _promise = false;
            Assert.Equal(Reports.TriggersThemselves, hold.For(Typing));
        }

        [Fact]
        public void LeftAwayByARunBeforeTheyComeBackWithTheFirstWrite()
        {
            var hold = New();
            hold.FoundAway();
            Assert.Equal(Reports.TriggersThemselves, hold.For(null));
            hold.Taken(Reports.TriggersThemselves);
            Assert.False(hold.Away);
            Assert.Equal(1, _returns);
        }

        /// <summary>The bytes by hand: 5A D1 02, pair 9, then LT's entry at 5 and RT's at 27.</summary>
        [Fact]
        public void TheirPairIsWrittenAsTheChipReadsIt()
        {
            var back = Reports.Mapping(AllyTriggerHold.Pair, Reports.TriggersThemselves);
            Assert.Equal(new byte[] { 0x5A, 0xD1, 0x02, 0x09, 0x2C, 0x01, 0x0D }, back.Take(7));
            Assert.Equal(new byte[] { 0x01, 0x0E }, back.Skip(27).Take(2));
            Assert.All(back.Skip(7).Take(20).Concat(back.Skip(29)), b => Assert.Equal(0, b));

            // LT types F1 (0x05), RT stays itself.
            var held = Reports.Mapping(AllyTriggerHold.Pair, Reports.Triggers(0x70, 0));
            Assert.Equal(new byte[] { 0x02, 0x00, 0x05 }, held.Skip(5).Take(3));
            Assert.Equal(new byte[] { 0x01, 0x0E }, held.Skip(27).Take(2));
        }

        [Fact]
        public void EveryStandInKeyCanBeATriggers()
        {
            foreach (var key in SecondarySilence.StandInKeys)
            {
                var pair = Reports.Triggers(key, key);
                Assert.Equal((2, 2), (pair.Type, pair.Type2));
                Assert.NotEqual(0, pair.Code);
            }
            // A key the chip can't type leaves the trigger a trigger, not dead.
            Assert.Equal(Reports.TriggersThemselves, Reports.Triggers(0xFF, 0xFF));
        }

        [Fact]
        public void TheOrdinaryMapNeverHasTheTriggers()
        {
            Assert.DoesNotContain(GamepadInputId.LT, Reports.Remappable);
            Assert.DoesNotContain(GamepadInputId.RT, Reports.Remappable);
            Assert.DoesNotContain(AllyTriggerHold.Pair, Reports.Wanted(id => (id, 0)).Select(w => w.Key));
        }

        [Theory]
        [InlineData("", false)]
        [InlineData("held\n", true)]
        [InlineData("held\nback\n", false)]
        [InlineData("held\nback\nheld\n", true)]
        [InlineData("held\nsomething\n", true)]
        [InlineData("held\nback", false)]
        public void TheGuardActsOnWhatItWasToldLast(string told, bool held) =>
            Assert.Equal(held, AllyTriggerGuardRules.HeldAtTheEnd(new StringReader(told)));

        [Fact]
        public void OnlyTheFlagWithItsFolderStartsTheGuard()
        {
            Assert.True(AllyTriggerGuardRules.IsGuardLaunch(new[] { "--trigger-guard", @"C:\x" }));
            Assert.False(AllyTriggerGuardRules.IsGuardLaunch(new[] { "--trigger-guard" }));
            Assert.False(AllyTriggerGuardRules.IsGuardLaunch(System.Array.Empty<string>()));
            Assert.False(AllyTriggerGuardRules.IsGuardLaunch(new[] { "--safe-mode", "--trigger-guard" }));
        }
    }
}
