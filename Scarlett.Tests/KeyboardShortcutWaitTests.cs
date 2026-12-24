using Scarlett.Services;
using Xunit;
using static Scarlett.Services.KeyboardShortcutWait;

namespace Scarlett.Tests
{
    /// <summary>The touch keyboard asked for with a back paddle held (KeyboardShortcutWait).</summary>
    public sealed class KeyboardShortcutWaitTests
    {
        private const int Settle = SettleMs, GiveUp = GiveUpMs;

        [Fact]
        public void WithNoPaddleHeldThePressTogglesAtOnce()
        {
            var wait = new KeyboardShortcutWait();
            Assert.Equal(PressResult.Toggle, wait.Press(showing: false, keysHeld: false, now: 0));
            Assert.False(wait.Waiting);
        }

        [Fact]
        public void AKeyboardThatIsUpClosesAtOnceEvenWithThePaddleHeld()
        {
            var wait = new KeyboardShortcutWait();
            Assert.Equal(PressResult.Toggle, wait.Press(showing: true, keysHeld: true, now: 0));
            Assert.False(wait.Waiting);
        }

        [Fact]
        public void ItOpensOnceThePaddleIsLetGoAndHasSettled()
        {
            var wait = new KeyboardShortcutWait();
            Assert.Equal(PressResult.Wait, wait.Press(false, true, 0));
            Assert.Equal(LookResult.Nothing, wait.Look(true, 500));
            Assert.Equal(LookResult.Nothing, wait.Look(false, 530));
            Assert.Equal(LookResult.Nothing, wait.Look(false, 530 + Settle - 1));
            Assert.Equal(LookResult.Open, wait.Look(false, 530 + Settle));
            Assert.False(wait.Waiting);
            Assert.Equal(LookResult.Nothing, wait.Look(false, 530 + Settle + 30)); // once only
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void PressingAgainWhileThePaddleIsHeldKeepsTheRequest(int repeats)
        {
            var wait = new KeyboardShortcutWait();
            wait.Press(false, true, 0);
            for (int i = 1; i <= repeats; i++)
                Assert.Equal(PressResult.StillWaiting, wait.Press(false, true, i * 300));
            Assert.Equal(LookResult.Nothing, wait.Look(false, 2000));
            Assert.Equal(LookResult.Open, wait.Look(false, 2000 + Settle));
        }

        [Fact]
        public void PressingAgainJustAfterThePaddleCameUpKeepsTheRequestToo()
        {
            var wait = new KeyboardShortcutWait();
            wait.Press(false, true, 0);
            wait.Look(false, 100);
            Assert.Equal(PressResult.StillWaiting, wait.Press(false, false, 150));
            Assert.Equal(LookResult.Open, wait.Look(false, 100 + Settle));
        }

        [Fact]
        public void ThePaddleHeldAgainBeforeItSettledIsWaitedOut()
        {
            var wait = new KeyboardShortcutWait();
            wait.Press(false, true, 0);
            wait.Look(false, 100);
            Assert.Equal(LookResult.Nothing, wait.Look(true, 200));
            Assert.Equal(LookResult.Nothing, wait.Look(false, 100 + Settle + 100));
            Assert.Equal(LookResult.Open, wait.Look(false, 100 + Settle + 100 + Settle));
        }

        [Fact]
        public void APaddleThatNeverComesUpGivesUp()
        {
            var wait = new KeyboardShortcutWait();
            wait.Press(false, true, 0);
            Assert.Equal(LookResult.Nothing, wait.Look(true, GiveUp - 1));
            Assert.Equal(LookResult.GiveUp, wait.Look(true, GiveUp));
            Assert.False(wait.Waiting);
            Assert.Equal(LookResult.Nothing, wait.Look(false, GiveUp + 1000));
        }

        [Fact]
        public void PressingAgainStartsTheTimeOver()
        {
            var wait = new KeyboardShortcutWait();
            wait.Press(false, true, 0);
            wait.Press(false, true, 8000);
            Assert.Equal(LookResult.Nothing, wait.Look(true, GiveUp));
            Assert.Equal(LookResult.GiveUp, wait.Look(true, 8000 + GiveUp));
        }

        [Fact]
        public void AKeyboardThatCameUpMeanwhileIsClosedAndNothingOpensAfterwards()
        {
            var wait = new KeyboardShortcutWait();
            wait.Press(false, true, 0);
            Assert.Equal(PressResult.Toggle, wait.Press(showing: true, keysHeld: true, now: 300));
            Assert.Equal(LookResult.Nothing, wait.Look(false, 300 + Settle));
        }

        [Fact]
        public void AfterItOpenedTheNextPressStartsAfresh()
        {
            var wait = new KeyboardShortcutWait();
            wait.Press(false, true, 0);
            wait.Look(false, 100);
            wait.Look(false, 100 + Settle);
            Assert.Equal(PressResult.Wait, wait.Press(false, true, 5000));
        }
    }
}
