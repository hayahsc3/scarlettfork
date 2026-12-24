using System;
using System.IO;

namespace Scarlett.Services
{
    /// <summary>Where the app keeps a script while it runs as administrator (<see cref="ElevatedCommand"/>).</summary>
    internal static class ElevatedScripts
    {
        /// <summary>In LocalState, whose real path elevated PowerShell sees too (not a redirected AppData path).</summary>
        private static string Folder => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "elevated");

        /// <summary>
        /// Writes <paramref name="script"/> where elevated PowerShell can check and run it. Null, with the reason in the log
        /// behind <paramref name="what"/> (such as "[Power] handoff"), when it can't. Dispose it once PowerShell has ended.
        /// </summary>
        public static StagedScript? Stage(string script, string what)
        {
            try
            {
                var staged = ElevatedCommand.Stage(script, Folder);
                DebugLogger.Log(staged == null
                    ? $"{what}: the app folder's path can't go into a script"
                    : $"{what}: script of {script.Length} characters, run from a checked file");
                return staged;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"{what}: the script couldn't be written: {ex.Message}");
                return null;
            }
        }
    }
}
