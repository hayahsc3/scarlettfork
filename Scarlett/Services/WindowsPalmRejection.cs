using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// Windows' own palm rejection (Settings → Touchpad → Taps → Touchpad sensitivity) off while desktop controls are on, on
    /// a Legion Go 2: Windows ignores the trackpad for a while after key presses, which desktop controls send all the time.
    /// When, and what to write, is <see cref="WindowsPalmRules"/>'s.
    /// The player's value always comes back. It is written to a file before anything is changed, and put back when desktop
    /// controls or the switch go off and when Scarlett closes. Should Scarlett end in any other way, a watcher does it: this program again, without a
    /// window, which waits for Scarlett to end and does nothing else. Scarlett's next start looks at the file too. And
    /// the change is never saved to the profile, so signing out undoes it whatever happens.
    /// </summary>
    internal static class WindowsPalmRejection
    {
        internal const string WatchFlag = "--palm-rejection-watch";
        private const string FileName = "windows-palm-rejection";
        private static readonly object Gate = new();
        private static bool _ours, _watched;
        private static string? _folder;

        /// <summary>Switch it off, or put the player's value back. <paramref name="folder"/>: where the note is kept.</summary>
        internal static void Set(bool off, string folder)
        {
            lock (Gate)
            {
                _folder = folder;
                try
                {
                    string file = Path.Combine(folder, FileName);
                    int? kept = Noted(file, out _);
                    if (!off && kept == null)
                    {
                        _ours = false;
                        return;
                    }
                    if (Read() is not { } settings)
                    {
                        DebugLogger.Log($"[Palm] Windows' touchpad settings can't be read (error {Marshal.GetLastWin32Error()}); left alone");
                        return;
                    }
                    int current = settings[Sensitivity];
                    var (write, keep) = WindowsPalmRules.Next(off, current, kept, _ours);
                    // The note first: whatever happens from here on finds it.
                    if (keep is { } value) File.WriteAllText(file, $"{value}\n{Environment.ProcessId}");
                    if (write is { } next && !Write(settings, next))
                    {
                        DebugLogger.Log($"[Palm] Windows' own palm rejection: {current} -> {next} refused (error {Marshal.GetLastWin32Error()})");
                        if (off && kept == null) File.Delete(file);
                        return;
                    }
                    if (keep == null && File.Exists(file)) File.Delete(file);
                    _ours = off && (keep != null || _ours);
                    if (write != null) DebugLogger.Log($"[Palm] Windows' own palm rejection {(off ? "off" : "back")}: touchpad sensitivity {current} -> {write}");
                    else if (kept != null && keep == null) DebugLogger.Log($"[Palm] touchpad sensitivity was changed to {current} in Windows; left like that");
                    if (off && keep != null && !_watched) StartWatcher(folder);
                }
                catch (Exception ex) { DebugLogger.Log($"[Palm] Windows' own palm rejection: {ex.Message}"); }
            }
        }

        /// <summary>Scarlett is closing: the player's value back.</summary>
        internal static void Close()
        {
            if (_folder is { } folder) Set(off: false, folder);
        }

        private static void StartWatcher(string folder)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            foreach (string arg in new[] { WatchFlag, Environment.ProcessId.ToString(), folder }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            _watched = process != null; // one is enough: it stays until this Scarlett ends
        }

        internal static bool IsWatcher(string[] args) => args.Length == 3 && args[0] == WatchFlag;

        /// <summary>The watcher: waits for the Scarlett that started it to end, and puts back what that one left behind.</summary>
        internal static int Watch(string[] args)
        {
            if (!int.TryParse(args[1], out int scarlett)) return 2;
            string file = Path.Combine(args[2], FileName);
            try
            {
                using var process = Process.GetProcessById(scarlett);
                process.WaitForExit();
            }
            catch (ArgumentException) { } // ended already
            try
            {
                // No note: Scarlett closed as it should. Another one's: it has started again and looks after it.
                if (Noted(file, out int by) is not { } kept || by != scarlett) return 0;
                if (Read() is not { } settings) return 1;
                if (settings[Sensitivity] == WindowsPalmRules.Off && !Write(settings, kept)) return 1;
                File.Delete(file);
                return 0;
            }
            catch { return 1; } // the note stays: Scarlett's next start puts it back
        }

        /// <summary>The player's value from the note, and the Scarlett that wrote it.</summary>
        private static int? Noted(string file, out int by)
        {
            by = 0;
            if (!File.Exists(file)) return null;
            string[] lines = File.ReadAllLines(file);
            if (lines.Length > 1) int.TryParse(lines[1], out by);
            return lines.Length > 0 ? WindowsPalmRules.Read(lines[0]) : null;
        }

        // TOUCHPAD_PARAMETERS_V1: 11 numbers, the first its version, the sixth the sensitivity.
        private const int Count = 11, Bytes = Count * sizeof(int), Sensitivity = 5;

        private static int[]? Read()
        {
            var settings = new int[Count];
            settings[0] = 1;
            return SystemParametersInfoW(0xAE /*SPI_GETTOUCHPADPARAMETERS*/, Bytes, settings, 0) ? settings : null;
        }

        /// <summary>For this sign-in only: not saved to the profile. The other settings go back as they are now.</summary>
        private static bool Write(int[] settings, int sensitivity)
        {
            settings[Sensitivity] = sensitivity;
            return SystemParametersInfoW(0xAF /*SPI_SETTOUCHPADPARAMETERS*/, Bytes, settings, 0);
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfoW(uint action, uint size, [In, Out] int[] settings, uint flags);
    }
}
