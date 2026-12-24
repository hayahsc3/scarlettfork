using Scarlett.Services;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>How long a game has been suspended: minutes, hours and minutes, and whole days from two days on.</summary>
    public class SuspendedTimeTests
    {
        [Theory]
        [InlineData(-5, "DurationMinutes", new[] { 1 })] // the clock was set back
        [InlineData(0, "DurationMinutes", new[] { 1 })]
        [InlineData(59, "DurationMinutes", new[] { 59 })]
        [InlineData(60, "DurationHoursMinutes", new[] { 1, 0 })]
        [InlineData(125, "DurationHoursMinutes", new[] { 2, 5 })]
        [InlineData(48 * 60 - 1, "DurationHoursMinutes", new[] { 47, 59 })]
        [InlineData(48 * 60, "DurationDays", new[] { 2 })]
        [InlineData(72 * 60 - 1, "DurationDays", new[] { 2 })]
        [InlineData(409 * 60, "DurationDays", new[] { 17 })]
        public void ItIsSaidInTheUnitThatFits(int minutes, string text, int[] values)
        {
            var (key, given) = SuspendedTime.Length(TimeSpan.FromMinutes(minutes));
            Assert.Equal(text, key);
            Assert.Equal(values, Array.ConvertAll(given, value => (int)value));
        }
    }
}
