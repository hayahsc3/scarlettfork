using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Library
{
    /// <summary>Amounts read from prices as the stores write them ("$1,299.99", "1.299,00 €", "¥7,700", "2 499 ₽").</summary>
    internal static class StorePrice
    {
        // Digits, with separators between them. A space (stores use the non-breaking ones) only before a group of three.
        private static readonly Regex Number = new(@"\d+(?:[.,'’\u066B\u066C]\d+|\s\d{3}(?!\d))*", RegexOptions.Compiled);

        /// <summary>
        /// The amount, 0 for "Free", or null without one. Only the last point or comma can start the decimals, and only
        /// with one or two digits after it: with three it separates thousands, as in "7,700". Arabic prices have separators
        /// of their own, one for decimals (U+066B) and one for thousands (U+066C).
        /// </summary>
        public static decimal? Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (text.Contains("Free", StringComparison.OrdinalIgnoreCase)) return 0;
            string number = Number.Match(text).Value;
            int last = number.LastIndexOfAny(new[] { '.', ',', '\u066B' });
            string decimals = last >= 0 && (number[last] == '\u066B' || number.Length - last - 1 is 1 or 2) ? number[(last + 1)..] : "";
            string whole = decimals.Length > 0 ? number[..last] : number;
            string digits = Digits(whole) + (decimals.Length > 0 ? "." + Digits(decimals) : "");
            return decimal.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ? amount : null;
        }

        /// <summary>The digits alone, in any script, as 0 to 9.</summary>
        private static string Digits(string text) => string.Concat(text.Where(char.IsDigit).Select(c => (int)char.GetNumericValue(c)));

        /// <summary>
        /// The amount of a price from a store that also gave another one as a number (<paramref name="known"/> is that one's
        /// text): a few currencies have three decimals (Kuwait's "KWD 5.500"), which the known pair shows.
        /// </summary>
        public static decimal? Parse(string? text, string? known, decimal? amount) =>
            Parse(text) is decimal read ? amount is > 0 && Parse(known) == amount * 1000 ? read / 1000 : read : null;

        /// <summary>
        /// A price before a discount, as a store sends it, or null when it is zero: Epic sends "0" for a game that isn't sold
        /// yet, and nothing was ever cheaper than that.
        /// </summary>
        public static string? BeforeDiscount(string? text) => Parse(text) == 0 ? null : text;
    }
}
