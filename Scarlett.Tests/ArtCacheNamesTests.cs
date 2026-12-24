using Scarlett.Services.Library;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ArtCacheNamesTests
    {
        [Fact]
        public void APicturesNameIsTheSameInEveryRun()
        {
            // SHA-256 of the address, written out: a name made from anything that changes between runs fails here.
            Assert.Equal("meta_276A1AC00BA4F0EA47EEEAFC", ArtCacheNames.ForUrl("https://example.com/a.jpg"));
            Assert.NotEqual(ArtCacheNames.ForUrl("https://example.com/a.jpg"), ArtCacheNames.ForUrl("https://example.com/b.jpg"));
        }

        [Theory]
        [InlineData("media_0A1B2C3D", true)]
        [InlineData("thumb_FFFFFFFF", true)]
        [InlineData("media_0A1B2C3D.miss", false)]
        [InlineData("media_player01", false)]
        [InlineData("meta_0A1B2C3D9", false)]
        [InlineData("steam_12345678", false)]
        public void OnlyOldThumbnailsAreTakenForLost(string name, bool lost) => Assert.Equal(lost, ArtCacheNames.IsLostThumbnail(name));
    }
}
