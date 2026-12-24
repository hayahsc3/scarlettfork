using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Who made a game, the year it came out and what kind of game it is, as the store record behind the page's
    /// description has them: the line beside the page's About heading. No WinUI here, so the tests compile it.
    /// </summary>
    public sealed class GameFacts
    {
        /// <summary>More genres than this say little and crowd out the rest.</summary>
        private const int MostGenres = 3;
        /// <summary>Dates outside these are stores' placeholders (1753, 9998), not when a game came out.</summary>
        private const int FirstYear = 1970;

        public string? Developer { get; set; }
        public int? Year { get; set; }
        public List<string> Genres { get; set; } = new();

        /// <summary>The facts a record has, or null when it has none of them.</summary>
        public static GameFacts? Of(string? developer, int? year, IEnumerable<string?>? genres = null)
        {
            var facts = new GameFacts { Developer = Clean(developer), Year = year };
            foreach (var genre in genres ?? Enumerable.Empty<string?>())
                if (Clean(genre) is string g && facts.Genres.Count < MostGenres && !facts.Genres.Contains(g, StringComparer.OrdinalIgnoreCase))
                    facts.Genres.Add(g);
            return facts.Line().Length > 0 ? facts : null;
        }

        /// <summary>"FromSoftware · 2022 · Action, RPG", with only what is known; "" when nothing is.</summary>
        public string Line() => string.Join(" · ", new[]
        {
            Developer, Year?.ToString(CultureInfo.InvariantCulture), Genres.Count > 0 ? string.Join(", ", Genres) : null,
        }.Where(part => !string.IsNullOrEmpty(part)));

        /// <summary>
        /// The year in a store's date, whatever its language and order ("24 Feb, 2017", "2017 年 2 月 24 日",
        /// "2017-02-24T00:00:00Z"): its four digits in a row. Null when there are none, or for a year that is a
        /// placeholder or still to come.
        /// </summary>
        public static int? YearIn(string? date)
        {
            if (date == null) return null;
            int year = 0, digits = 0;
            for (int i = 0; i <= date.Length; i++)
            {
                // Any script's digits: Arabic dates may use their own.
                int digit = i < date.Length ? CharUnicodeInfo.GetDecimalDigitValue(date[i]) : -1;
                if (digit >= 0) { year = digits < 4 ? year * 10 + digit : 0; digits++; continue; }
                if (digits == 4 && year >= FirstYear && year <= DateTime.UtcNow.Year) return year;
                year = digits = 0;
            }
            return null;
        }

        private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }
}
