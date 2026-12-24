using System.Threading;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ThreadPoolTests
    {
        /// <summary>
        /// Without it the tests that wait for PowerShell leave none of the pool's threads for the pipe and HTTP tests, which
        /// then fail now and then on a machine with few processors.
        /// </summary>
        [Fact]
        public void ThePoolStartsWithThreadsToSpare()
        {
            ThreadPool.GetMinThreads(out int workers, out _);
            Assert.True(workers >= 64, $"The pool starts with {workers} threads: ThreadPoolMinThreads in Scarlett.Tests.csproj isn't in effect.");
        }
    }
}
