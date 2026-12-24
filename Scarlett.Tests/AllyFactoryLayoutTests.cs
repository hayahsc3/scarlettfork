using Scarlett.Services.Devices;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The mapping an Ally's controller comes with, written when the buttons go back to Armoury Crate (AllyFactoryLayout).</summary>
    public sealed class AllyFactoryLayoutTests
    {
        private const int Header = 5, Entry = 11;

        private static byte[] Report(byte pair) => AllyFactoryLayout.Reports().Single(r => r[3] == pair);
        private static byte[] EntryOf(byte[] report, int index) => report.Skip(Header + index * Entry).Take(Entry).ToArray();
        private static byte[] Filled(params byte[] start) => start.Concat(new byte[Entry - start.Length]).ToArray();

        [Fact]
        public void EveryPairScarlettWritesIsPutBackAndNoOther()
        {
            // View and Menu (7) and the triggers (9) are never Scarlett's to change.
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 8 }, AllyFactoryLayout.Reports().Select(r => r[3]));
            foreach (var report in AllyFactoryLayout.Reports())
            {
                Assert.Equal(64, report.Length);
                Assert.Equal(new byte[] { 0x5A, 0xD1, 0x02 }, report.Take(3));
                Assert.Equal(0x2C, report[4]);
                // Four entries, then nothing.
                Assert.All(report.Skip(Header + 4 * Entry), b => Assert.Equal(0, b));
            }
        }

        [Fact]
        public void EveryFrontButtonIsItself()
        {
            // Pair, then the controller codes of its two buttons: the same as AllyController's own.
            var expected = new (byte Pair, byte First, byte Second)[]
            {
                (1, 0x09, 0x0A), (2, 0x0B, 0x0C), (3, 0x07, 0x08), (4, 0x05, 0x06), (5, 0x01, 0x02), (6, 0x03, 0x04),
            };
            foreach (var (pair, first, second) in expected)
            {
                Assert.Equal(Filled(1, first), EntryOf(Report(pair), 0));
                Assert.Equal(Filled(1, second), EntryOf(Report(pair), 2));
            }
        }

        [Fact]
        public void TheBackPaddlesAreThemselvesAgain()
        {
            // Not Scarlett's F13 and F14, nor the D-pad: the codes the paddles have of their own, alone and as modifiers.
            var paddles = Report(8);
            Assert.Equal(Filled(2, 0, 0x8E), EntryOf(paddles, 0));
            Assert.Equal(Filled(2, 0, 0x8E), EntryOf(paddles, 1));
            Assert.Equal(Filled(2, 0, 0x8F), EntryOf(paddles, 2));
            Assert.Equal(Filled(2, 0, 0x8F), EntryOf(paddles, 3));
        }

        [Fact]
        public void PaddleShortcutsComeBack()
        {
            Assert.Equal(Filled(5, 0, 0, 0x19), EntryOf(Report(1), 1));                         // D-pad up: touch keyboard
            Assert.Equal(Filled(4, 0, 0, 0, 0, 3, 0x8C, 0x88, 0x76), EntryOf(Report(1), 3));    // D-pad down: Ctrl+Shift+Esc
            Assert.Equal(Filled(4, 0, 0, 0, 0, 2, 0x82, 0x23), EntryOf(Report(2), 1));          // D-pad left: Win+D
            Assert.Equal(Filled(4, 0, 0, 0, 0, 2, 0x82, 0x0D), EntryOf(Report(2), 3));          // D-pad right: Win+Tab
            Assert.Equal(Filled(5, 0, 0, 0x16), EntryOf(Report(5), 1));                         // A: screenshot
            Assert.Equal(Filled(4, 0, 0, 0, 0, 2, 0x82, 0x31), EntryOf(Report(5), 3));          // B: Win+N
            Assert.Equal(Filled(4, 0, 0, 0, 0, 2, 0x82, 0x4D), EntryOf(Report(6), 1));          // X: Win+P
            Assert.Equal(Filled(5, 0, 0, 0x1E), EntryOf(Report(6), 3));                         // Y: record
            // Bumpers and stick clicks have none.
            foreach (byte pair in new byte[] { 3, 4 })
                foreach (int slot in new[] { 1, 3 }) Assert.Equal(new byte[Entry], EntryOf(Report(pair), slot));
        }
    }
}
