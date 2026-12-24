using Scarlett.Services.Library;
using System;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class GameFactsTests
    {
        [Theory]
        [InlineData("24 Feb, 2017", 2017)]
        [InlineData("Feb 24, 2022", 2022)]
        [InlineData("2017 年 2 月 24 日", 2017)]
        [InlineData("24 فبراير, 2022", 2022)]
        [InlineData("٢٤ فبراير ٢٠٢٢", 2022)]
        [InlineData("2018-10-01T22:00:00.0000000Z", 2018)]
        [InlineData("2015-05-19T01:00:00+0200", 2015)]
        [InlineData("1998", 1998)]
        [InlineData("1753-01-01T00:00:00Z", null)]
        [InlineData("9998-12-30T00:00:00Z", null)]
        [InlineData("20170224", null)]
        [InlineData("Coming soon", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void FindsTheYearInAStoresDate(string? date, int? year) => Assert.Equal(year, GameFacts.YearIn(date));

        [Fact]
        public void AYearStillToComeIsNotWhenItCameOut() => Assert.Null(GameFacts.YearIn($"{DateTime.UtcNow.Year + 1}-01-01"));

        [Fact]
        public void TheLineHasOnlyWhatIsKnown()
        {
            Assert.Equal("FromSoftware · 2022 · Action, RPG", GameFacts.Of("FromSoftware", 2022, new[] { "Action", "RPG" })!.Line());
            Assert.Equal("1998", GameFacts.Of(" ", 1998)!.Line());
            Assert.Equal("Action", GameFacts.Of(null, null, new[] { null, "", " Action " })!.Line());
            Assert.Null(GameFacts.Of("", null, new[] { " " }));
        }

        [Fact]
        public void KeepsThreeDifferentGenres() =>
            Assert.Equal("Action, Indie, RPG", GameFacts.Of(null, null, new[] { "Action", "action", "Indie", "RPG", "Strategy" })!.Line());

        [Fact]
        public void SteamsFactsTakeTheFirstDeveloperAndLeaveOutHowItIsSold()
        {
            var d = GameMetadata.ParseSteam("1", """
                { "1": { "success": true, "data": { "name": "T", "developers": [ "Crystal &amp; Co", "Feral Interactive (Mac)" ],
                  "release_date": { "coming_soon": false, "date": "5 Mar, 2013" },
                  "genres": [ { "id": "37", "description": "Free To Play" }, { "id": "1", "description": "Action" }, { "id": "70", "description": "Early Access" }, { "id": "25", "description": "Adventure" } ] } } }
                """);

            Assert.Equal("Crystal & Co · 2013 · Action, Adventure", d!.Facts!.Line());
        }

        [Fact]
        public void AnUnreleasedSteamGameHasNoYear()
        {
            var d = GameMetadata.ParseSteam("1", """{ "1": { "success": true, "data": { "developers": [ "Dev" ], "release_date": { "coming_soon": true, "date": "2020" } } } }""");

            Assert.Equal("Dev", d!.Facts!.Line());
        }

        [Theory]
        [InlineData("""{ "1": { "success": true, "data": { "name": "T" } } }""")]
        [InlineData("""{ "1": { "success": true, "data": { "developers": "x", "release_date": "x", "genres": "x" } } }""")]
        [InlineData("""{ "1": { "success": true, "data": { "developers": [ 5 ], "release_date": { }, "genres": [ 5, { "id": 1 } ] } } }""")]
        public void ASteamRecordWithoutFactsStillParses(string json)
        {
            var d = GameMetadata.ParseSteam("1", json);

            Assert.NotNull(d);
            Assert.Null(d!.Facts);
        }

        [Fact]
        public void XboxsFactsComeFromItsCategoriesElseItsCategory()
        {
            static string Product(string properties) => """
                { "Products": [ { "ProductId": "X1", "LocalizedProperties": [ { "ProductTitle": "T", "DeveloperName": "FromSoftware, Inc." } ],
                  "MarketProperties": [ { "OriginalReleaseDate": "2022-02-25T00:00:00.0000000Z" } ], "Properties": PROPS } ] }
                """.Replace("PROPS", properties);

            Assert.Equal("FromSoftware, Inc. · 2022 · Action & adventure, Role playing",
                GameMetadata.ParseXbox(Product("""{ "Category": "Action & adventure", "Categories": [ "Action & adventure", "Role playing" ] }"""))!.Facts!.Line());
            Assert.Equal("FromSoftware, Inc. · 2022 · Racing & flying",
                GameMetadata.ParseXbox(Product("""{ "Category": "Racing & flying", "Categories": null }"""))!.Facts!.Line());
            Assert.Equal("FromSoftware, Inc. · 2022", GameMetadata.ParseXbox(Product("null"))!.Facts!.Line());
            Assert.Null(GameMetadata.ParseXbox("""{ "Products": [ { "ProductId": "X1", "LocalizedProperties": [ { "ProductTitle": "T" } ] } ] }""")!.Facts);
        }

        [Fact]
        public void GogsMainRecordHasTheYearAndItsNewerOneTheRest()
        {
            Assert.Equal("2015", GameMetadata.ParseGog("""{ "id": 5, "title": "T", "release_date": "2015-05-19T01:00:00+0200" }""")!.Facts!.Line());
            Assert.Null(GameMetadata.ParseGog("""{ "id": 5, "title": "T", "release_date": null }""")!.Facts);
            Assert.Equal("CD PROJEKT RED · 2015 · Juego de rol, Acción, Fantasía", GameMetadata.ParseGogFacts("""
                { "_embedded": { "product": { "globalReleaseDate": "2015-05-19T00:00:00+02:00" }, "developers": [ { "name": "CD PROJEKT RED" } ],
                  "tags": [ { "name": "Juego de rol" }, { "name": "Acción" }, { "name": "Fantasía" } ] } }
                """)!.Line());
        }

        [Theory]
        [InlineData("en-us", "en-US")]
        [InlineData("en-GB", "en-US")]
        [InlineData("es-mx", "es-ES")]
        [InlineData("zh-cn", "zh-Hans")]
        [InlineData("zh-hans-cn", "zh-Hans")]
        [InlineData("zh-tw", null)]
        [InlineData("zh-hant-tw", null)]
        [InlineData("it-it", null)]
        [InlineData("pt-br", null)]
        [InlineData("ar", null)]
        public void GogIsAskedOnlyInLanguagesItHasGenresIn(string language, string? locale) => Assert.Equal(locale, GameMetadata.GogLocale(language));

        [Theory]
        [InlineData("""{ }""")]
        [InlineData("""[]""")]
        [InlineData("""{ "_embedded": 5 }""")]
        [InlineData("""{ "_embedded": { "product": 5, "developers": null } }""")]
        [InlineData("not json")]
        public void AGogAnswerWithoutFactsIsNull(string json) => Assert.Null(GameMetadata.ParseGogFacts(json));

        [Fact]
        public void ThePagesCacheKeepsTheFacts()
        {
            var folder = Path.Combine(Path.GetTempPath(), "scarlett-facts-" + Guid.NewGuid().ToString("N"));
            try
            {
                new MetadataCache(folder).Save("eldenring", new GameDetails { Description = "Text", Facts = GameFacts.Of("FromSoftware", 2022, new[] { "Action", "RPG" }) });
                Assert.Equal("FromSoftware · 2022 · Action, RPG", new MetadataCache(folder).Load("eldenring")!.Facts!.Line());

                // A file from before they were kept.
                File.WriteAllText(Path.Combine(folder, "old.json"), """{ "Description": "Text" }""");
                Assert.Null(new MetadataCache(folder).Load("old")!.Facts);
            }
            finally { Directory.Delete(folder, true); }
        }
    }
}
