namespace Scarlett.Services
{
    /// <summary>
    /// In place of the app's log, which writes to %LOCALAPPDATA%\Scarlett: tests leave the files of a Scarlett on the same
    /// computer alone.
    /// </summary>
    internal static class DebugLogger
    {
        public static void Log(string message) { }
    }
}
