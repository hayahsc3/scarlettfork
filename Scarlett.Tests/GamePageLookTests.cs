using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class GamePageLookTests
    {
        private static GameCopy Copy(GameSource source, CopyState state) => new(source, state, null, null, null);

        private static readonly GameCopy[] Copies =
        {
            Copy(GameSource.Steam, CopyState.Installed), Copy(GameSource.Epic, CopyState.Owned),
            Copy(GameSource.Xbox, CopyState.GamePass), Copy(GameSource.Gog, CopyState.NotOwned),
        };

        [Fact]
        public void EveryCopyYouHaveHasAPill() =>
            Assert.Equal(new[] { GameSource.Steam, GameSource.Epic, GameSource.Xbox },
                GamePageLook.Pills(Copies, new ScarlettSettingsData()).Select(c => c.Source));

        [Fact]
        public void MinimalUiLeavesThePillsOut() =>
            Assert.Empty(GamePageLook.Pills(Copies, new ScarlettSettingsData { MinimalHomeUi = true }));

        [Fact]
        public void TheLogoIsTheTitleUnlessGameLogosIsOff()
        {
            Assert.True(GamePageLook.ShowsLogo(new ScarlettSettingsData()));
            Assert.False(GamePageLook.ShowsLogo(new ScarlettSettingsData { HideHomeGameLogos = true }));
        }

        [Fact]
        public void TheTwoSettingsAreIndependent()
        {
            Assert.True(GamePageLook.ShowsLogo(new ScarlettSettingsData { MinimalHomeUi = true }));
            Assert.Equal(3, GamePageLook.Pills(Copies, new ScarlettSettingsData { HideHomeGameLogos = true }).Count());
        }

        [Fact]
        public void AnOpenPageFollowsTheseSettingsOnly()
        {
            Assert.True(GamePageLook.Follows(nameof(ScarlettSettingsData.HideHomeGameLogos)));
            Assert.True(GamePageLook.Follows(nameof(ScarlettSettingsData.MinimalHomeUi)));
            Assert.False(GamePageLook.Follows(nameof(ScarlettSettingsData.HideEmulatedCartridges)));
        }
    }
}
