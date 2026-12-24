using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LevelSendsTests
    {
        [Fact]
        public void OnlyTheLastLevelSetGoesOutOfThoseThatWaited()
        {
            var work = new List<Action>();
            var sent = new List<(LevelSlider, int)>();
            var sends = new LevelSends((s, l) => sent.Add((s, l)), work.Add);
            sends.Set(LevelSlider.Volume, 20);
            sends.Set(LevelSlider.Volume, 25);
            sends.Set(LevelSlider.Volume, 30);
            Assert.Empty(sent); // nothing on the calling thread
            Assert.Single(work)();
            Assert.Equal(new[] { (LevelSlider.Volume, 30) }, sent);
        }

        [Fact]
        public void ALevelSetWhileAnotherGoesOutFollowsIt()
        {
            var work = new List<Action>();
            var sent = new List<int>();
            LevelSends? sends = null;
            sends = new LevelSends((_, l) =>
            {
                sent.Add(l);
                if (l != 20) return;
                sends!.Set(LevelSlider.Volume, 25);
                sends.Set(LevelSlider.Volume, 30);
            }, work.Add);
            sends.Set(LevelSlider.Volume, 20);
            Assert.Single(work)();
            Assert.Equal(new[] { 20, 30 }, sent);
            Assert.Single(work); // the same sending took it: never two at once
        }

        [Fact]
        public void TheSlidersDoNotReplaceEachOther()
        {
            var work = new List<Action>();
            var sent = new List<(LevelSlider, int)>();
            var sends = new LevelSends((s, l) => sent.Add((s, l)), work.Add);
            sends.Set(LevelSlider.Volume, 20);
            sends.Set(LevelSlider.Brightness, 70);
            Assert.Single(work)();
            Assert.Equal(2, sent.Count);
            Assert.Contains((LevelSlider.Volume, 20), sent);
            Assert.Contains((LevelSlider.Brightness, 70), sent);
        }

        [Fact]
        public void AFailedSendHoldsNothingUp()
        {
            var work = new List<Action>();
            var sent = new List<int>();
            var sends = new LevelSends((_, l) =>
            {
                if (l == 20) throw new InvalidOperationException("no output device");
                sent.Add(l);
            }, work.Add);
            var mark = sends.Mark();
            sends.Set(LevelSlider.Volume, 20);
            Assert.Single(work)();
            Assert.True(sends.Changed(LevelSlider.Volume, mark));
            Assert.False(sends.Changed(LevelSlider.Volume, sends.Mark())); // the next read is taken as it is
            sends.Set(LevelSlider.Volume, 25);
            work[1]();
            Assert.Equal(new[] { 25 }, sent);
        }

        [Fact]
        public void AReadIsOldWhileALevelIsOnItsWayAndIfItBeganBeforeItArrived()
        {
            var work = new List<Action>();
            LevelSends? sends = null;
            bool changedWhileSending = false;
            sends = new LevelSends((_, _) => changedWhileSending = sends!.Changed(LevelSlider.Volume, sends.Mark()), work.Add);
            var before = sends.Mark();
            Assert.False(sends.Changed(LevelSlider.Volume, before));
            sends.Set(LevelSlider.Volume, 40);
            var waiting = sends.Mark();
            Assert.True(sends.Changed(LevelSlider.Volume, waiting));
            work[0]();
            Assert.True(changedWhileSending);
            Assert.True(sends.Changed(LevelSlider.Volume, before));
            Assert.True(sends.Changed(LevelSlider.Volume, waiting));
            Assert.False(sends.Changed(LevelSlider.Volume, sends.Mark())); // hardware keys pressed since show
            Assert.False(sends.Changed(LevelSlider.Brightness, before));
        }

        [Fact]
        public void ClosingWaitsForTheLastLevelButNotForever()
        {
            using var go = new ManualResetEventSlim();
            var sent = new List<int>();
            var sends = new LevelSends((_, l) => { go.Wait(); lock (sent) sent.Add(l); });
            Assert.True(sends.Finish(TimeSpan.Zero)); // nothing on its way
            sends.Set(LevelSlider.Volume, 35);
            sends.Set(LevelSlider.Volume, 40);
            Assert.False(sends.Finish(TimeSpan.FromMilliseconds(30)));
            go.Set();
            Assert.True(sends.Finish(TimeSpan.FromSeconds(10)));
            Assert.Equal(40, sent[^1]);
        }

        [Fact]
        public void HeldPressesOnRealThreadsEndOnTheLastLevelOneAtATime()
        {
            int inside = 0, most = 0, last = -1;
            var sends = new LevelSends((_, l) =>
            {
                most = Math.Max(most, Interlocked.Increment(ref inside));
                Thread.Yield();
                last = l;
                Interlocked.Decrement(ref inside);
            });
            for (int round = 0; round < 200; round++)
            {
                for (int l = 0; l <= 100; l += 5) sends.Set(LevelSlider.Volume, l);
                Assert.True(sends.Finish(TimeSpan.FromSeconds(10)));
                Assert.Equal(100, last);
            }
            Assert.Equal(1, most);
        }
    }
}
