using Scarlett.Surfaces;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LibraryRefreshTests
    {
        [Fact]
        public async Task ManualRefreshChecksForNewPurchasesEvenWithAFreshCache()
        {
            var installed = new TaskCompletionSource();
            var owned = new TaskCompletionSource();
            bool forced = false;

            var refresh = LibraryRefresh.ManualAsync(() => installed.Task, force =>
            {
                forced = force;
                return owned.Task;
            });

            installed.SetResult();
            Assert.True(forced);
            Assert.False(refresh.IsCompleted);
            owned.SetResult();
            await refresh;
        }
    }
}
