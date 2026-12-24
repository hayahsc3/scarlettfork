using Scarlett.Services.Devices;
using Xunit;

namespace Scarlett.Tests
{
    public class ChargeLimitAnswersTests
    {
        [Fact]
        public void ARefusedLimitGoesBackToTheLastOneTaken()
        {
            var limit = new ChargeLimitAnswers(100);
            Assert.False(limit.GoesBack(limit.Send(), 80, took: true));
            Assert.Equal(80, limit.Taken);
            Assert.True(limit.GoesBack(limit.Send(), 100, took: false));
            Assert.Equal(80, limit.Taken);
            // Never set before: back to that.
            var never = new ChargeLimitAnswers(null);
            Assert.True(never.GoesBack(never.Send(), 80, took: false));
            Assert.Null(never.Taken);
        }

        [Fact]
        public void ANewerChoiceIsDecidedByItsOwnAnswer()
        {
            var limit = new ChargeLimitAnswers(100);
            int first = limit.Send(), second = limit.Send();
            Assert.False(limit.GoesBack(first, 80, took: false));
            // Both refused: back to what was in force before either, not to the first of them.
            Assert.True(limit.GoesBack(second, 60, took: false));
            Assert.Equal(100, limit.Taken);
        }
    }
}
