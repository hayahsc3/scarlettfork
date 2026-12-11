using Scarlett.HostApi;
using Scarlett.Surfaces;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Home's built-in shelves on <c>home.shelf</c> (docs/surface-contracts.md, "Built-in contributions"): their IDs,
    /// owner and order, and when each shows, which is when Home showed it before the registry asked.
    /// </summary>
    public sealed class HomeShelvesTests
    {
        private static ContributionRegistry Registry()
        {
            var registry = new ContributionRegistry();
            HomeShelves.Register(registry);
            return registry;
        }

        [Fact]
        public void TheBuiltInShelvesAreScarlettsInHomesOrder()
        {
            var all = Registry().All(HomeShelves.Point);
            Assert.Equal("home.shelf", HomeShelves.Point.Id);
            Assert.Equal(new[] { HomeShelves.QuickResumeDock, HomeShelves.QuickResumeStrip, HomeShelves.QuickResumeRow, HomeShelves.Recent },
                all.Select(c => c.Id));
            Assert.Equal(new[] { 0, 100, 200, 300 }, all.Select(c => c.Order));
            Assert.All(all, c => Assert.Equal(ContributionRegistry.ScarlettOwner, c.Owner));
            Assert.Equal(new[] { "home.quickResume.dock", "home.quickResume.strip", "carousel", "carousel" }, all.Select(c => c.Value.Piece));
        }

        [Theory]
        [InlineData(0, 0, new[] { HomeShelves.Recent })]
        [InlineData(0, 2, new[] { HomeShelves.QuickResumeRow, HomeShelves.Recent })]
        [InlineData(1, 0, new[] { HomeShelves.Recent })]
        [InlineData(1, 1, new[] { HomeShelves.QuickResumeStrip, HomeShelves.Recent })]
        [InlineData(2, 0, new[] { HomeShelves.Recent })]
        [InlineData(2, 3, new[] { HomeShelves.QuickResumeDock, HomeShelves.Recent })]
        public void QuickResumeShowsWhereItGoesOnlyWithGamesInIt(int placement, int games, string[] expected)
        {
            // The placement as Row (0), Strip (1) or Dock (2).
            var registry = Registry();
            var context = new HomeShelfContext((QuickResumePlacement)placement, games);
            Assert.Equal(expected, registry.Visible(HomeShelves.Point, context).Select(c => c.Id));
            foreach (var shelf in registry.All(HomeShelves.Point))
                Assert.Equal(expected.Contains(shelf.Id), HomeShelves.Shows(registry, shelf.Id, context));
        }

        [Fact]
        public void AShelfNobodyRegisteredDoesNotShow() =>
            Assert.False(HomeShelves.Shows(new ContributionRegistry(), HomeShelves.Recent, new HomeShelfContext(QuickResumePlacement.Row, 0)));
    }
}
