using System;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class NoticeRulesTests
    {
        [Fact]
        public void InformationIsShortAndErrorsStayLonger()
        {
            Assert.Equal(TimeSpan.FromSeconds(3), NoticeRules.Duration(NoticeKind.Info, "Saved"));
            Assert.Equal(TimeSpan.FromSeconds(5), NoticeRules.Duration(NoticeKind.Error, "Couldn't remove the gamepad restart"));
        }

        [Fact]
        public void TextPastOneLineGetsLonger()
        {
            string longText = new('a', NoticeRules.OneLine + 1), shortText = new('a', NoticeRules.OneLine);
            Assert.Equal(TimeSpan.FromSeconds(3), NoticeRules.Duration(NoticeKind.Info, shortText));
            Assert.Equal(TimeSpan.FromSeconds(4.5), NoticeRules.Duration(NoticeKind.Info, longText));
            Assert.Equal(TimeSpan.FromSeconds(6.5), NoticeRules.Duration(NoticeKind.Error, longText));
        }

        [Fact]
        public void WorkInProgressStaysUntilTheSafetyLimit() =>
            Assert.Equal(NoticeRules.WorkingLimit, NoticeRules.Duration(NoticeKind.Working, "Connecting to Home"));
    }
}
