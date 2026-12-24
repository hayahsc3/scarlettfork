using Scarlett.Models;
using Scarlett.Services.Library;
using System.Globalization;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class StorePriceTests
    {
        [Theory]
        [InlineData("$59.99", "59.99")]
        [InlineData("12,99€", "12.99")]
        [InlineData("€ 4,5", "4.5")]
        [InlineData("0,49 €", "0.49")]
        [InlineData("₹ 499", "499")]
        [InlineData("59,99 zł", "59.99")]
        // From a thousand up: these read as 7.70, 64.80, 2.49 and 1.29.
        [InlineData("¥7,700", "7700")]
        [InlineData("₩ 64,800", "64800")]
        [InlineData("₹ 2,499.00", "2499.00")]
        [InlineData("1.299,00 €", "1299.00")]
        [InlineData("Rp 1.064.999", "1064999")]
        [InlineData("₹ 1,29,999.00", "129999.00")]
        [InlineData("CHF 1’299.90", "1299.90")]
        [InlineData("2 499 ₽", "2499")]
        [InlineData("1 299,00 kr", "1299.00")]
        [InlineData("1\u00A0299,00\u00A0kr", "1299.00")]
        [InlineData("1\u202F299,00\u00A0€", "1299.00")]
        [InlineData("S/.12.90", "12.90")]
        [InlineData("1\u066C299\u066B50 ر.س", "1299.50")]
        [InlineData("١\u066C٢٩٩\u066B٥٠ ر.س", "1299.50")]
        [InlineData("٥\u066B٥٠٠ د.ك", "5.500")]
        [InlineData("٧\u066C٧٠٠", "7700")]
        [InlineData("Free", "0")]
        [InlineData("Free now", "0")]
        public void ReadsWhatTheStoresWrite(string text, string amount) =>
            Assert.Equal(decimal.Parse(amount, CultureInfo.InvariantCulture), StorePrice.Parse(text));

        [Theory]
        [InlineData(null)]
        [InlineData(" ")]
        [InlineData("Coming soon")]
        public void NoNumberIsNoPrice(string? text) => Assert.Null(StorePrice.Parse(text));

        [Fact]
        public void ADiscountShowsFromAThousandUp() =>
            Assert.Equal(50, FrontPicks.Discount(3850m, StorePrice.Parse("¥7,700", "¥3,850", 3850m)));

        [Fact]
        public void ThreeDecimalsAreReadLikeTheKnownPrice()
        {
            Assert.Equal(11.000m, StorePrice.Parse("KWD 11.000", "KWD 5.500", 5.5m));
            Assert.Equal(11000m, StorePrice.Parse("Rp 11.000", "Rp 5.500", 5500m));
            Assert.Equal(11000m, StorePrice.Parse("Rp 11.000", null, null));
            Assert.Null(StorePrice.Parse(null, "KWD 5.500", 5.5m));
        }

        /// <summary>Epic's "0" for a game that is free soon: its tile said "Free soon (was 0)".</summary>
        [Theory]
        [InlineData("0")]
        [InlineData("€0.00")]
        [InlineData("US$0.00")]
        public void AnOfferHasNoZeroPriceBefore(string text) =>
            Assert.Null(new StoreOffer { Source = GameSource.Epic, PriceText = "Free soon", RegularText = text }.RegularText);

        [Theory]
        [InlineData("€29.99")]
        [InlineData("¥10,000")]
        [InlineData("€0,99")]
        public void ARealOneStays(string text) =>
            Assert.Equal(text, new StoreOffer { Source = GameSource.Epic, RegularText = text }.RegularText);
    }
}
