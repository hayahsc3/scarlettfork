using System;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// Notices that the device couldn't come back from a hibernate Scarlett asked for. A small file says since when the
    /// power plans have held Scarlett's hibernate timeout; it goes when they no longer do. When Scarlett starts and the
    /// file is still there, Scarlett didn't get to close. That alone means little (a crash, the power lost), so Windows'
    /// own record decides: Kernel-Boot 16, "Windows failed to resume from hibernate", logged by the start that followed.
    /// The file then remembers the failure until the player has been told. Nothing here depends on suspended games, and
    /// nothing is done to them. Free of Windows, so it can be tested.
    /// </summary>
    internal sealed class HibernateWatch
    {
        public const string FileName = "hibernate-watch.json";

        private readonly string _path;
        private readonly Func<DateTime> _utcNow;

        public HibernateWatch(string path, Func<DateTime>? utcNow = null)
        {
            _path = path;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        /// <summary>A failed resume was found and the player hasn't been told yet.</summary>
        public bool FailureToTell => Read()?.Failed == true;

        /// <summary>With <see cref="FailureToTell"/>: the Hibernate setting it happened with, to turn it on again.</summary>
        public string? FailedMode => Read() is { Failed: true } state ? state.Mode : null;

        /// <summary>
        /// The plans hold Scarlett's timeout from now on. Keeps the time of a watch already under way. A failure not told yet
        /// is dropped: it switched Hibernate off, so the player has turned it on again, and the next one must be noticed.
        /// </summary>
        public void Begin()
        {
            if (Read() is not { Failed: false }) Write(_utcNow(), failed: false);
        }

        /// <summary>The plans hold Windows' own timeouts again. A failure not told yet stays.</summary>
        public void End()
        {
            if (!FailureToTell) Delete();
        }

        /// <summary>The player has been told.</summary>
        public void Told() => Delete();

        /// <summary>
        /// At start, before anything is planned: whether the last run ended in a hibernate the device didn't come back
        /// from. <paramref name="query"/> asks Windows' event log (<see cref="FailedResumeQueryArguments"/>) and returns
        /// null when it can't be read; then nothing is claimed. Each failure is found once. <paramref name="mode"/>: the
        /// setting it happened with (<see cref="FailedMode"/>).
        /// </summary>
        public bool FoundFailedResume(Func<string, string?> query, string mode)
        {
            if (Read() is not { Failed: false } watch) return false;
            if (!FailedResume(query(FailedResumeQueryArguments(watch.Since))))
            {
                Delete();
                return false;
            }
            Write(watch.Since, failed: true, mode);
            return true;
        }

        /// <summary>The query for Windows' record of a failed resume since <paramref name="sinceUtc"/>: the newest only.</summary>
        public static string FailedResumeQueryArguments(DateTime sinceUtc) =>
            "qe System /q:\"*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and (EventID=16) and TimeCreated[@SystemTime>='"
            + sinceUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)
            + "']]]\" /f:xml /c:1 /rd:true";

        /// <summary>Whether there is such an event in the query's XML.</summary>
        public static bool FailedResume(string? eventsXml) => eventsXml != null && Regex.IsMatch(eventsXml, @"<EventID[^>]*>\s*16\s*<");

        private sealed record State(DateTime Since, bool Failed, string? Mode);

        private State? Read()
        {
            try
            {
                if (!File.Exists(_path)) return null;
                var node = JsonNode.Parse(File.ReadAllText(_path));
                if (!DateTime.TryParse((string?)node?["since"], CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var since)) return null;
                return new State(since, (bool?)node?["failed"] == true, (string?)node?["mode"]);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] hibernate: the watch file is unreadable: {ex.Message}");
                return null;
            }
        }

        private void Write(DateTime sinceUtc, bool failed, string? mode = null)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                string text = new JsonObject { ["since"] = sinceUtc.ToString("O", CultureInfo.InvariantCulture), ["failed"] = failed, ["mode"] = mode }.ToJsonString();
                string temp = _path + ".tmp";
                // On the drive before the device sleeps: it is read after a start that lost everything else.
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] hibernate: the watch file couldn't be written: {ex.Message}"); }
        }

        private void Delete()
        {
            try { File.Delete(_path); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] hibernate: the watch file couldn't be removed: {ex.Message}"); }
        }
    }
}
