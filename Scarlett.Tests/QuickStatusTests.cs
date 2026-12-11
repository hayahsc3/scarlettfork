using Scarlett.Services;
using System;
using System.Globalization;
using Xunit;

namespace Scarlett.Tests
{
    public class QuickStatusTests
    {
        [Fact]
        public void NoConnectionOrNoInternetIsOffline()
        {
            Assert.Equal(NetworkLink.Offline, QuickStatus.Link(connected: false, internet: false, wlan: false, ethernet: false));
            // Only the local network behind the Wi-Fi.
            Assert.Equal(NetworkLink.Offline, QuickStatus.Link(connected: true, internet: false, wlan: true, ethernet: false));
        }

        [Fact]
        public void OnlineItIsWiFiEthernetOrAnotherWay()
        {
            Assert.Equal(NetworkLink.WiFi, QuickStatus.Link(connected: true, internet: true, wlan: true, ethernet: false));
            Assert.Equal(NetworkLink.Ethernet, QuickStatus.Link(connected: true, internet: true, wlan: false, ethernet: true));
            Assert.Equal(NetworkLink.Other, QuickStatus.Link(connected: true, internet: true, wlan: false, ethernet: false));
        }

        [Theory]
        [InlineData(0, QuickStatus.WiFi1Glyph)]
        [InlineData(1, QuickStatus.WiFi1Glyph)]
        [InlineData(2, QuickStatus.WiFi2Glyph)]
        [InlineData(3, QuickStatus.WiFi3Glyph)]
        [InlineData(4, QuickStatus.WiFiGlyph)]
        [InlineData(5, QuickStatus.WiFiGlyph)]
        public void WiFiShowsItsSignalInWindowsFourSteps(int bars, string glyph) =>
            Assert.Equal(glyph, QuickStatus.NetworkGlyph(NetworkLink.WiFi, bars));

        [Fact]
        public void AnUnknownSignalCountsAsFull()
        {
            Assert.Equal(QuickStatus.WiFiGlyph, QuickStatus.NetworkGlyph(NetworkLink.WiFi, null));
            Assert.False(QuickStatus.ShowsMissingBars(NetworkLink.WiFi, null));
        }

        [Fact]
        public void OnlyAWeakWiFiSignalShowsTheBarsItLacks()
        {
            Assert.True(QuickStatus.ShowsMissingBars(NetworkLink.WiFi, 2));
            Assert.False(QuickStatus.ShowsMissingBars(NetworkLink.WiFi, 5));
            Assert.False(QuickStatus.ShowsMissingBars(NetworkLink.Ethernet, 2));
            Assert.False(QuickStatus.ShowsMissingBars(NetworkLink.Offline, null));
        }

        [Fact]
        public void TheOtherLinksHaveTheirOwnIcons()
        {
            Assert.Equal(QuickStatus.EthernetGlyph, QuickStatus.NetworkGlyph(NetworkLink.Ethernet, null));
            Assert.Equal(QuickStatus.OtherGlyph, QuickStatus.NetworkGlyph(NetworkLink.Other, null));
            Assert.Equal(QuickStatus.OfflineGlyph, QuickStatus.NetworkGlyph(NetworkLink.Offline, 3));
        }

        [Fact]
        public void NoCapacityMeansNoBatteryToShow()
        {
            Assert.Null(QuickStatus.BatteryPercent(null, null));
            Assert.Null(QuickStatus.BatteryPercent(0, 0));
            Assert.Null(QuickStatus.BatteryPercent(50000, null));
        }

        [Fact]
        public void TheChargeIsRoundedAndKeptWithinAHundred()
        {
            Assert.Equal(67, QuickStatus.BatteryPercent(60000, 40000));
            Assert.Equal(100, QuickStatus.BatteryPercent(60000, 61000));
            Assert.Equal(0, QuickStatus.BatteryPercent(60000, 0));
            Assert.Equal("67%", QuickStatus.BatteryText(67));
        }

        [Fact]
        public void TheBatteryIconGoesInTenthsAsHomeDrawsIt()
        {
            Assert.Equal("", QuickStatus.BatteryGlyph(5, charging: false));
            Assert.Equal("", QuickStatus.BatteryGlyph(67, charging: false));
            Assert.Equal("", QuickStatus.BatteryGlyph(100, charging: false));
            Assert.Equal("", QuickStatus.BatteryGlyph(67, charging: true));
            Assert.Equal("", QuickStatus.BatteryGlyph(100, charging: true));
        }

        [Fact]
        public void TheClockFollowsTheTwentyFourHourSetting()
        {
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
                var evening = new DateTime(2026, 12, 11, 21, 5, 0);
                Assert.Equal("21:05", QuickStatus.Clock(evening, clock24h: true));
                Assert.Equal("9:05 PM", QuickStatus.Clock(evening, clock24h: false));
            }
            finally { CultureInfo.CurrentCulture = culture; }
        }

        [Fact]
        public void AnOverlayUnderTheStripMovesJustBelowIt()
        {
            // The strip at 1700..1900 x 12..64; a top right overlay at 1750, 12, 150 x 40 overlaps it: 12 px under it.
            Assert.Equal(76, QuickStatus.OverlayY(1750, 12, 150, 40, 1700, 12, 200, 52, 12));
        }

        [Fact]
        public void AnOverlayClearOfTheStripStaysWhereItIs()
        {
            // Top left, and bottom right.
            Assert.Equal(12, QuickStatus.OverlayY(12, 12, 150, 40, 1700, 12, 200, 52, 12));
            Assert.Equal(1000, QuickStatus.OverlayY(1750, 1000, 150, 40, 1700, 12, 200, 52, 12));
            // No strip.
            Assert.Equal(12, QuickStatus.OverlayY(1750, 12, 150, 40, 0, 0, 0, 0, 12));
        }
    }
}
