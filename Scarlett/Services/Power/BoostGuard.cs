using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Takes a boost off a ROG Ally when Scarlett is gone, however it went (closed, crashed, ended in Task Manager): the
    /// firmware keeps the last limits written, and nothing else would ever lower them. On a Legion Go Scarlett's elevated
    /// helper does this; an Ally has none, so it is this executable once more with <see cref="BoostGuardRules.Flag"/>: no
    /// window, no WinUI, asleep on its input until that ends. It is started by the first limit that boosts and told about
    /// each one before it is written; without it nothing boosts. Only the write thread of <see cref="AllyPower"/> calls it.
    /// </summary>
    internal static class BoostGuard
    {
        private static Process? _guard;
        private static StreamWriter? _tell;
        private static bool _failed;
        /// <summary>The line it was last told: the limits are written again every few seconds, and the same line would only wake it.</summary>
        private static string? _told;

        /// <summary>
        /// Say what is about to be written. False when these limits must not be: they boost, and no guard could be started
        /// (tried once per run) or told.
        /// </summary>
        internal static bool Tell(BoostLimits limits)
        {
            if (!limits.Boosts && _guard == null) return true;
            // The second time for a guard that ended since: started again.
            for (int i = 0; i < 2; i++)
            {
                if (_guard == null && !Start()) break;
                try
                {
                    if (_guard!.HasExited) throw new IOException("it has ended");
                    string line = BoostGuardRules.Line(limits);
                    if (line != _told) _tell!.WriteLine(line);
                    _told = line;
                    return true;
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Power] boost guard not told: {ex.Message}");
                    Forget();
                    if (!limits.Boosts) return true;
                }
            }
            return !limits.Boosts;
        }

        private static bool Start()
        {
            if (_failed || Environment.ProcessPath is not { } exe) return false;
            try
            {
                var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false) };
                start.ArgumentList.Add(BoostGuardRules.Flag);
                _guard = Process.Start(start);
                if (_guard == null) throw new InvalidOperationException("Windows didn't start it");
                _tell = _guard.StandardInput;
                _tell.AutoFlush = true;
                DebugLogger.Log($"[Power] boost guard started ({_guard.Id})");
                return true;
            }
            catch (Exception ex)
            {
                _failed = true;
                Forget();
                DebugLogger.Log($"[Power] boost guard not started: {ex.Message}. No limit boosts until Scarlett starts again");
                return false;
            }
        }

        private static void Forget()
        {
            try { _tell?.Dispose(); } catch { }
            try { _guard?.Dispose(); } catch { }
            _tell = null;
            _guard = null;
            _told = null;
        }

        /// <summary>The guard's own process (Program.Main): waits for Scarlett's end, then writes the last limit without its boost.</summary>
        internal static int Run()
        {
            int watts;
            using (var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false))) watts = BoostGuardRules.Listen(input);
            // Only ever on an Ally, inside its own range, whatever was read.
            if (watts <= 0 || (AllyModel.Current ?? AllyModel.Unrecognized) is not { } model) return 0;
            var level = model.PowerLimits(watts);
            bool taken = AllyPower.WriteThree(level) is { Accepted: true };
            DebugLogger.Log($"[Power] Scarlett is gone with a boost in force: {level} W written{(taken ? "" : ", not taken")}");
            DebugLogger.Flush();
            return taken ? 0 : 1;
        }
    }
}
