using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// A test that needs Windows itself (PowerShell, a named mapping). Anywhere else it shows as skipped, with the reason,
    /// never as passed. The build runs on Windows, where it is a plain [Fact].
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class FactOnWindowsAttribute : FactAttribute
    {
        public FactOnWindowsAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "Runs on Windows only.";
        }
    }

    /// <summary>The same for a [Theory], such as one about names that only mean something to Windows.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class TheoryOnWindowsAttribute : TheoryAttribute
    {
        public TheoryOnWindowsAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "Runs on Windows only.";
        }
    }
}
