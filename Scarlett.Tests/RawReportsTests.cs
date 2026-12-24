using System;
using System.Buffers.Binary;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class RawReportsTests
    {
        private static byte[] Message(uint type, long device, int size, int count, params byte[] reports)
        {
            var message = new byte[32 + reports.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(message, type);
            BinaryPrimitives.WriteInt64LittleEndian(message.AsSpan(8), device);
            BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(24), size);
            BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(28), count);
            reports.CopyTo(message, 32);
            return message;
        }

        [Fact]
        public void Reads_every_report_of_a_batch_in_order()
        {
            Assert.True(RawReports.TryRead(Message(2, 0x1234, 2, 3, 1, 2, 3, 4, 5, 6), out var reports));
            Assert.Equal((IntPtr)0x1234, reports.Device);
            Assert.Equal(3, reports.Count);
            Assert.Equal(new byte[] { 1, 2 }, reports[0].ToArray());
            Assert.Equal(new byte[] { 3, 4 }, reports[1].ToArray());
            Assert.Equal(new byte[] { 5, 6 }, reports.Latest.ToArray());
        }

        [Fact]
        public void Bytes_after_the_reports_are_left_out()
        {
            Assert.True(RawReports.TryRead(Message(2, 1, 2, 1, 7, 8, 0, 0, 0), out var reports));
            Assert.Equal(new byte[] { 7, 8 }, reports.Latest.ToArray());
        }

        [Theory]
        [InlineData(0u, 2, 1)]                     // a mouse
        [InlineData(1u, 2, 1)]                     // a keyboard
        [InlineData(2u, 0, 1)]
        [InlineData(2u, 2, 0)]
        [InlineData(2u, -2, 1)]
        [InlineData(2u, 2, 3)]                     // says more reports than it holds
        [InlineData(2u, int.MaxValue, int.MaxValue)]
        public void Refuses_what_holds_no_whole_report(uint type, int size, int count) =>
            Assert.False(RawReports.TryRead(Message(type, 1, size, count, 1, 2, 3, 4), out _));

        [Fact]
        public void Refuses_a_message_cut_short()
        {
            Assert.False(RawReports.TryRead(default, out _));
            Assert.False(RawReports.TryRead(Message(2, 1, 2, 1).AsSpan(0, 31), out _));
        }
    }
}
