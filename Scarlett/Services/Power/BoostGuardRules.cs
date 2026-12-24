using System.Globalization;
using System.IO;

// Pure: no process, no firmware, so the tests can check every rule (Scarlett.Tests/BoostGuardTests.cs).
namespace Scarlett.Services.Power
{
    /// <summary>
    /// What Scarlett tells the boost guard (<see cref="BoostGuard"/>), one line each time: the steady watts to go level at
    /// should Scarlett end now, or 0 when nothing boosts. The end of the input is Scarlett's end.
    /// </summary>
    internal static class BoostGuardRules
    {
        /// <summary>The switch that starts Scarlett.exe as the guard.</summary>
        internal const string Flag = "--boost-guard";

        internal static bool IsGuardLaunch(string[] args) => args.Length > 0 && args[0] == Flag;

        /// <summary>The line for the limits about to be written.</summary>
        internal static string Line(BoostLimits limits) => (limits.Boosts ? limits.Steady : 0).ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// Reads until Scarlett is gone, then says the watts to go level at, 0 for nothing to do. A line that isn't watts
        /// counts for nothing: the one before stands.
        /// </summary>
        internal static int Listen(TextReader fromScarlett)
        {
            int watts = 0;
            while (fromScarlett.ReadLine() is { } line)
                if (int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out int said) && said < 100) watts = said;
            return watts;
        }
    }
}
