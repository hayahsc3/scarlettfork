using System;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    internal static class LibraryRefresh
    {
        public static Task ManualAsync(Func<Task> scanInstalled, Func<bool, Task> loadOwned) =>
            Task.WhenAll(scanInstalled(), loadOwned(true));
    }
}
