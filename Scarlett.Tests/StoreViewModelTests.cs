using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class StoreViewModelTests
    {
        private static StoreGame Game(string title) => new() { Key = title.Replace(" ", "").ToLowerInvariant(), Title = title };

        private static List<StoreGame> Games(string prefix, int count) =>
            Enumerable.Range(1, count).Select(i => Game($"{prefix} {i}")).ToList();

        private sealed class Harness
        {
            public readonly List<(string Title, List<StoreGame> Games)> Shelves = new();
            public readonly Dictionary<string, StoreGame> Known = new();
            public bool Loading;
            public Func<string, List<StoreGame>> Search = _ => new();
            public readonly List<string> Searched = new();
            public readonly List<StoreGame> Opened = new();
            public readonly List<StoreSection> OpenedSections = new();
            public int ResultsChanged, StatusChanged;
            public readonly StoreViewModel Model;

            public Harness(params (string Title, List<StoreGame> Games)[] shelves)
            {
                Shelves.AddRange(shelves);
                foreach (var (_, games) in shelves) foreach (var g in games) Known[g.Key] = g;
                Model = new StoreViewModel(() => Shelves, () => Loading, Known, q =>
                {
                    Searched.Add(q);
                    return Task.FromResult(Search(q));
                }, Opened.Add, OpenedSections.Add);
                Model.ResultsChanged += () => ResultsChanged++;
                Model.StatusChanged += () => StatusChanged++;
                Model.PickFront();
            }

            public string[] Shown(int section) => Model.Sections()[section].Shown.Select(g => g.Title).ToArray();
        }

        /// <summary>Top sellers 1–8, New releases 1–3 and one free game: the front takes Top sellers 1, the free game and New releases 1.</summary>
        private static Harness Store() =>
            new(("Top sellers", Games("Top", 8)), ("New releases", Games("New", 3)), ("Free games", Games("Free", 1)));

        [Fact]
        public void TheContractIdsNeverChange()
        {
            // A theme's layout binds to these (phase 4): a renamed ID would break every theme that uses it.
            var model = new Harness().Model;
            Assert.Equal(
                new[] { "store.front", "store.games", "store.loading", "store.search.status", "store.sections" },
                model.FeedIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal(
                new[] { "store.open", "store.search", "store.search.typed" },
                model.ActionIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal("viewall:3", StoreViewModel.ViewAllId(3));
        }

        [Fact]
        public void UnderTheFrontTheShelvesSkipItsGamesAndPreviewFive()
        {
            var h = Store();
            Assert.Equal("Top 1", h.Model.Front?.Feature?.Game.Title);
            Assert.Equal("Free 1", h.Model.Front?.TopSpot?.Game.Title);
            Assert.Equal("New 1", h.Model.Front?.BottomSpot?.Game.Title);
            Assert.True(h.Model.ShowsFront);

            var sections = h.Model.Sections();
            Assert.Equal(new[] { "Top sellers", "New releases", "Free games" }, sections.Select(s => s.Title));
            Assert.Equal(new[] { 0, 1, 2 }, sections.Select(s => s.Index));
            Assert.Equal(new[] { "Top 2", "Top 3", "Top 4", "Top 5", "Top 6" }, h.Shown(0));
            Assert.Equal(new[] { "New 2", "New 3" }, h.Shown(1));
            Assert.Empty(h.Shown(2));
            // View all is there whenever the row shows fewer games than the shelf has.
            Assert.All(sections, s => Assert.True(s.ViewAll));
            Assert.Same(h.Shelves[0].Games, sections[0].Games);

            // Prices are fetched for the front first, then the previews.
            Assert.Equal(new[] { "Top 1", "Free 1", "New 1", "Top 2", "Top 3", "Top 4", "Top 5", "Top 6", "New 2", "New 3" },
                h.Model.Previewed(h.Shelves).Select(g => g.Title));
        }

        [Fact]
        public void WhileLoadingTheShelvesShowTheirFirstGames()
        {
            var h = Store();
            h.Loading = true;
            Assert.False(h.Model.ShowsFront);
            Assert.True(h.Model.Read(StoreViewModel.LoadingFeed) is true);
            Assert.Equal(new[] { "Top 1", "Top 2", "Top 3", "Top 4", "Top 5" }, h.Shown(0));
            Assert.Equal(new[] { "New 1", "New 2", "New 3" }, h.Shown(1));
            var sections = h.Model.Sections();
            Assert.True(sections[0].ViewAll);
            Assert.False(sections[1].ViewAll);
            Assert.False(sections[2].ViewAll);
        }

        [Fact]
        public async Task ResultsComeFirstAlwaysWithViewAllAndHideTheFront()
        {
            var h = Store();
            h.Search = _ => new() { Game("Hades"), Game("Hades II") };
            await h.Model.SearchAsync("  hades ", 0);

            Assert.Equal(new[] { "hades" }, h.Searched);
            Assert.Equal("hades", h.Model.Results?.Query);
            Assert.False(h.Model.ShowsFront);
            var results = h.Model.Sections()[0];
            Assert.True(results.IsResults);
            Assert.Equal("hades", results.Title);
            Assert.Equal(new[] { "Hades", "Hades II" }, results.Shown.Select(g => g.Title));
            Assert.True(results.ViewAll);
            // Without the front, the shelves start from their first game again.
            Assert.Equal(new[] { "Top 1", "Top 2", "Top 3", "Top 4", "Top 5" }, h.Shown(1));
            Assert.True(h.Known.ContainsKey("hadesii"));
            Assert.Equal(new StoreSearchState(StoreSearchStatus.Done, "hades", 2), h.Model.Read(StoreViewModel.SearchStatusFeed));
            Assert.Equal(1, h.ResultsChanged);
            Assert.Equal(2, h.StatusChanged); // searching, then found
        }

        [Fact]
        public async Task TheSameQueryOrAShortOneDoesNotSearchAgainAndAnEmptyBoxClears()
        {
            var h = Store();
            h.Search = _ => new() { Game("Celeste") };
            await h.Model.SearchAsync("celeste", 0);
            await h.Model.SearchAsync("celeste ", 0); // already showing
            await h.Model.SearchAsync("c", 0); // too short: the results stay
            Assert.Equal(new[] { "celeste" }, h.Searched);
            Assert.Equal("celeste", h.Model.Results?.Query);

            await h.Model.SearchAsync(" ", 0); // an empty box goes back to the shelves
            Assert.Null(h.Model.Results);
            Assert.True(h.Model.ShowsFront);
            Assert.Equal(StoreSearchStatus.None, h.Model.SearchState.Status);
            Assert.Equal(2, h.ResultsChanged);
        }

        [Fact]
        public async Task TypingAgainCancelsTheSearchWaitingForAPause()
        {
            var h = Store();
            h.Search = q => new() { Game(q) };
            var typed = h.Model.SearchAsync("celeste", StoreViewModel.TypingPauseMs);
            await h.Model.SearchAsync("hades", 0);
            await typed;
            Assert.Equal(new[] { "hades" }, h.Searched);
            Assert.Equal("hades", h.Model.Results?.Query);
        }

        [Theory]
        [InlineData("zelda")]
        [InlineData("z")]
        public async Task GoingBackFromASearchStillRunningPutsTheLineBack(string backTo)
        {
            var never = new TaskCompletionSource<List<StoreGame>>();
            var model = new StoreViewModel(() => new List<(string, List<StoreGame>)>(), () => false, new(),
                q => q == "zelda" ? Task.FromResult(new List<StoreGame> { Game("Zelda") }) : never.Task, _ => { }, _ => { });
            await model.SearchAsync("zelda", 0);
            var running = model.SearchAsync("zeldab", 0);
            Assert.Equal(StoreSearchStatus.Searching, model.SearchState.Status);

            await model.SearchAsync(backTo, 0);
            Assert.Equal(new StoreSearchState(StoreSearchStatus.Done, "zelda", 1), model.SearchState);

            never.SetResult(new() { Game("Late") });
            await running;
            Assert.Equal(new StoreSearchState(StoreSearchStatus.Done, "zelda", 1), model.SearchState);
            Assert.Equal("zelda", model.Results?.Query);
        }

        [Fact]
        public async Task ATooShortSearchWithNoResultsLeavesNoLine()
        {
            var never = new TaskCompletionSource<List<StoreGame>>();
            var model = new StoreViewModel(() => new List<(string, List<StoreGame>)>(), () => false, new(), _ => never.Task, _ => { }, _ => { });
            _ = model.SearchAsync("ze", 0);
            await model.SearchAsync("z", 0);
            Assert.Equal(new StoreSearchState(StoreSearchStatus.None), model.SearchState);
        }

        [Fact]
        public async Task AFailedSearchSaysSoAndKeepsTheLastResults()
        {
            var h = Store();
            h.Search = _ => new() { Game("Tunic") };
            await h.Model.SearchAsync("tunic", 0);
            h.Search = _ => throw new InvalidOperationException("offline");
            await h.Model.SearchAsync("balatro", 0);
            Assert.Equal(StoreSearchStatus.Failed, h.Model.SearchState.Status);
            Assert.Equal("tunic", h.Model.Results?.Query);
        }

        [Fact]
        public async Task AFrontTileKeepsTheShelfsGameWhenASearchListsItAgain()
        {
            var h = Store();
            var shelfCopy = h.Shelves[0].Games[0];
            var searchCopy = Game("Top 1");
            h.Search = _ => new() { searchCopy };
            await h.Model.SearchAsync("top", 0);

            Assert.Same(shelfCopy, h.Model.GameFor(new StoreTile("top1", Front: true)));
            Assert.Same(searchCopy, h.Model.GameFor(new StoreTile("top1", Front: false)));
            Assert.True(h.Model.Run(StoreViewModel.Open, new StoreTile("top1", Front: true)));
            Assert.True(h.Model.Run(StoreViewModel.Open, new StoreTile("new2", Front: false)));
            Assert.Equal(new[] { shelfCopy, h.Shelves[1].Games[1] }, h.Opened);
        }

        [Fact]
        public async Task ViewAllOpensItsRowAndTheResultsFallBackToTheFirstShelf()
        {
            var h = Store();
            Assert.True(h.Model.Run(StoreViewModel.Open, new StoreTile(StoreViewModel.ViewAllId(1), Front: false)));
            Assert.Equal("New releases", h.OpenedSections[0].Title);
            Assert.Same(h.Shelves[1].Games, h.OpenedSections[0].Games);

            h.Search = _ => new() { Game("Hades") };
            await h.Model.SearchAsync("hades", 0);
            Assert.True(h.Model.Run(StoreViewModel.Open, new StoreTile(StoreViewModel.ViewAllId(-1), Front: false)));
            Assert.True(h.OpenedSections[1].IsResults);
            Assert.Equal("hades", h.OpenedSections[1].Title);

            // The results' tile after the results went away.
            await h.Model.SearchAsync("", 0);
            Assert.True(h.Model.Run(StoreViewModel.Open, new StoreTile(StoreViewModel.ViewAllId(-1), Front: false)));
            Assert.Equal("Top sellers", h.OpenedSections[2].Title);

            Assert.False(h.Model.Run(StoreViewModel.Open, new StoreTile(StoreViewModel.ViewAllId(3), Front: false)));
            Assert.False(h.Model.Run(StoreViewModel.Open, new StoreTile("viewall:x", Front: false)));
            Assert.False(h.Model.Run(StoreViewModel.Open, new StoreTile("unknown", Front: false)));
            Assert.False(h.Model.Run(StoreViewModel.Open, "top1")); // not a tile
            Assert.False(h.Model.Run(StoreViewModel.Search, 42));
            Assert.False(h.Model.Run("store.unknown"));
            Assert.Equal(3, h.OpenedSections.Count);
            Assert.Empty(h.Opened);
        }

        [Fact]
        public void NoShelvesMeansNoFrontNoRowsAndNothingToOpen()
        {
            var h = new Harness();
            Assert.Null(h.Model.Front?.Feature);
            Assert.Empty(h.Model.Sections());
            Assert.Empty(h.Model.Previewed(h.Shelves));
            Assert.Null(h.Model.GameFor(new StoreTile("top1", Front: true)));
            Assert.False(h.Model.Run(StoreViewModel.Open, new StoreTile(StoreViewModel.ViewAllId(0), Front: false)));
            Assert.Equal(new StoreSearchState(StoreSearchStatus.None), h.Model.Read(StoreViewModel.SearchStatusFeed));
        }

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>Every feed's value now, as a test compares it: the front and the rows by the games they show.</summary>
        private static Dictionary<string, object?> Snapshot(StoreViewModel model)
        {
            var values = new Dictionary<string, object?>();
            foreach (var id in model.FeedIds) values[id] = model.Read(id);
            return values;
        }

        private static string Picked(FrontPicks.Pick<StoreGame>? pick) => pick == null ? "" : pick.Game.Key + "@" + pick.Shelf;

        private static bool SameValue(object? a, object? b) => (a, b) switch
        {
            (FrontPicks.Store<StoreGame> x, FrontPicks.Store<StoreGame> y) =>
                (Picked(x.Feature), Picked(x.TopSpot), Picked(x.BottomSpot)) == (Picked(y.Feature), Picked(y.TopSpot), Picked(y.BottomSpot))
                && x.Deals.Select(g => g.Key).SequenceEqual(y.Deals.Select(g => g.Key)),
            (IReadOnlyList<StoreSection> x, IReadOnlyList<StoreSection> y) =>
                x.Select(r => (r.Title, r.Index, r.ViewAll, r.Games.Count, string.Join(",", r.Shown.Select(g => g.Key))))
                    .SequenceEqual(y.Select(r => (r.Title, r.Index, r.ViewAll, r.Games.Count, string.Join(",", r.Shown.Select(g => g.Key))))),
            (List<StoreGame> x, List<StoreGame> y) => x.Select(g => g.Key).SequenceEqual(y.Select(g => g.Key)),
            _ => Equals(a, b),
        };

        [Fact]
        public async Task FeedChangedNamesEachChangedFeedOnceAndNothingElse()
        {
            var h = Store();
            var told = new List<string>();
            h.Model.FeedChanged += told.Add;

            void Check(string what, Action call)
            {
                var before = Snapshot(h.Model);
                told.Clear();
                call();
                var after = Snapshot(h.Model);
                var changed = h.Model.FeedIds.Where(id => !SameValue(before[id], after[id])).OrderBy(id => id, StringComparer.Ordinal).ToArray();
                Assert.True(told.Count == told.Distinct().Count(), $"{what}: a feed was announced twice: {string.Join(", ", told)}");
                Assert.True(changed.SequenceEqual(told.OrderBy(id => id, StringComparer.Ordinal)),
                    $"{what}: changed {string.Join(", ", changed)}; announced {string.Join(", ", told)}");
            }

            Check("the same front again", () => h.Model.PickFront());
            Check("the shelves start loading", () => { h.Loading = true; h.Model.ShelvesChanged(); });
            Check("told again with nothing changed", () => h.Model.ShelvesChanged());
            Check("they finish with a new top seller", () =>
            {
                h.Shelves[0].Games.Insert(0, Game("Zelda"));
                h.Loading = false;
                h.Model.ShelvesChanged();
            });
            Check("the front picked from them", () => h.Model.PickFront());
            Check("the front picked again", () => h.Model.PickFront());
            Check("open a tile", () => h.Model.Run(StoreViewModel.Open, new StoreTile("top2", Front: false)));
            Assert.NotEmpty(h.Opened);

            // A search says what it is doing as it goes, and the rows change when it finds: each announced when it happens.
            h.Search = _ => new() { Game("Hades") };
            told.Clear();
            await h.Model.SearchAsync("hades", 0);
            Assert.Equal(new[] { StoreViewModel.SearchStatusFeed, StoreViewModel.SectionsFeed, StoreViewModel.GamesFeed, StoreViewModel.SearchStatusFeed }, told);
            told.Clear();
            await h.Model.SearchAsync("hades", 0); // already showing
            Assert.Empty(told);
            told.Clear();
            await h.Model.SearchAsync("", 0);
            Assert.Equal(new[] { StoreViewModel.SearchStatusFeed, StoreViewModel.SectionsFeed, StoreViewModel.GamesFeed }, told);
            told.Clear();
            await h.Model.SearchAsync("", 0); // already empty
            Assert.Empty(told);
        }

        [Fact]
        public void WithNothingNotedYetTheShelvesChangingAnnouncesEveryFeed()
        {
            // Something started listening after the last change: what the shelves changed can't be compared, so every feed
            // is announced once; from then on only what differs.
            var h = Store();
            var told = new List<string>();
            h.Model.FeedChanged += told.Add;
            h.Model.ShelvesChanged();
            Assert.Equal(h.Model.FeedIds.OrderBy(id => id, StringComparer.Ordinal), told.OrderBy(id => id, StringComparer.Ordinal));
            told.Clear();
            h.Model.ShelvesChanged();
            Assert.Empty(told);
        }

        [Fact]
        public async Task NothingIsNotedWithoutAListener()
        {
            // No subscriber: the calls behave as before and nothing is announced to anyone.
            var h = Store();
            h.Loading = true;
            h.Model.ShelvesChanged();
            h.Loading = false;
            h.Model.ShelvesChanged();
            h.Model.PickFront();
            h.Search = _ => new() { Game("Hades") };
            await h.Model.SearchAsync("hades", 0);
            Assert.Equal("hades", h.Model.Results?.Query);
            Assert.Equal(1, h.ResultsChanged);
            Assert.Equal(2, h.StatusChanged);
        }
    }
}
