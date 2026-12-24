using Scarlett.Controls;
using Xunit;

namespace Scarlett.Tests
{
    public class SliderFitTests
    {
        [Theory]
        [InlineData(0, 140)]   // not measured yet
        [InlineData(700, 140)]
        [InlineData(530, 140)]   // 1280 wide at 100 %: as before
        [InlineData(490, 100)]
        [InlineData(450, 60)]
        [InlineData(449, 0)]   // too short to read: the arrows and the value stay
        [InlineData(387, 0)]   // Interface size 125 %: the row's name had no room at all
        public void TheBarGivesWayToTheRowsName(double list, double bar) => Assert.Equal(bar, SliderFit.Bar(list));

        [Theory]
        [InlineData(0, double.PositiveInfinity)]
        [InlineData(530, double.PositiveInfinity)]
        [InlineData(460, 184)]
        [InlineData(387, 154)]
        public void ChosenWordsLeaveTheNameMostOfTheRow(double list, double width) => Assert.Equal(width, SliderFit.Words(list));

        [Fact]
        public void AValueWithoutABarTakesLessRoom() => Assert.True(SliderFit.Value(0) < SliderFit.Value(140));
    }
}
