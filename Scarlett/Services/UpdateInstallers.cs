using System;
using System.IO;

namespace Scarlett.Services
{
    /// <summary>
    /// The setup files <see cref="UpdateCheck"/> downloaded for earlier updates. Apart from it so the tests can check that
    /// nothing else in the folder goes with them.
    /// </summary>
    internal static class UpdateInstallers
    {
        /// <summary>Deletes every ScarlettSetup-*.exe in the folder that isn't in use; returns how many went.</summary>
        internal static int DeleteOld(string folder)
        {
            if (!Directory.Exists(folder)) return 0;
            int deleted = 0;
            long bytes = 0;
            foreach (var file in Directory.EnumerateFiles(folder, "ScarlettSetup-*.exe"))
            {
                try
                {
                    long size = new FileInfo(file).Length;
                    File.Delete(file);
                    deleted++;
                    bytes += size;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (deleted > 0) DebugLogger.Log($"[Update] deleted {deleted} old setup file(s), {bytes / (1024 * 1024)} MB");
            return deleted;
        }
    }
}
