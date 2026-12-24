using System;
using System.IO;
using System.Text;
using System.Threading;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// <see cref="ScreenPower"/>'s work, with the display and the state file passed in so it can be tested: brightness 0
    /// under the black sleep screen, the player's own brightness on disk first, so any later run can put it back.
    /// </summary>
    internal sealed class DimmedScreen
    {
        /// <summary>For a screen left dark whose own brightness is lost: easy to see, and not glaring at night.</summary>
        private const int WhenLost = 50;

        /// <summary>Set to 0, a display may say a little more: displays round to steps of their own.</summary>
        private const int DarkUpTo = 3;

        private const int ReadAttempts = 5;

        private readonly Func<string> _file;
        private readonly Func<int?> _brightness;
        private readonly Action<int> _set;

        /// <param name="brightness">The display's brightness in percent, or null when it doesn't say.</param>
        public DimmedScreen(Func<string> file, Func<int?> brightness, Action<int> set)
        {
            _file = file;
            _brightness = brightness;
            _set = set;
        }

        public bool IsOff => File.Exists(_file());

        public void TurnOff()
        {
            if (IsOff) return; // already off: keep the original brightness
            if (_brightness() is not int brightness) { DebugLogger.Log("[Sleep] brightness unknown; screen left on"); return; }
            try { Save(brightness.ToString()); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] brightness not saved, screen left on: {ex.Message}");
                try { File.Delete(_file()); } catch { } // half written, it would say that the screen is off
                return;
            }
            _set(0);
            DebugLogger.Log($"[Sleep] screen off (brightness {brightness}% → 0)");
        }

        public void TurnOn()
        {
            try
            {
                if (!IsOff) return;
                if (Saved() is int saved)
                {
                    _set(Math.Clamp(saved, 0, 100));
                    File.Delete(_file());
                    DebugLogger.Log($"[Sleep] screen on (brightness {saved}%)");
                    return;
                }
                // Damaged by a power cut. Lit means that the screen never went dark, or the player has raised it since.
                bool lit = _brightness() is > DarkUpTo;
                if (!lit) _set(WhenLost);
                DebugLogger.Log($"[Sleep] its brightness was lost: {(lit ? "the screen is lit, left as it is" : $"screen on at {WhenLost}%")}");
                File.Delete(_file());
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] screen not turned back on: {ex.Message}"); }
        }

        /// <summary>The player's brightness, or null when the file is damaged or can't be read.</summary>
        private int? Saved()
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return int.TryParse(File.ReadAllText(_file()).Trim(), out int brightness) ? brightness : null; }
                catch (Exception) when (attempt < ReadAttempts) { Thread.Sleep(100); } // held by a virus scanner for a moment
                catch (Exception ex) { DebugLogger.Log($"[Sleep] the saved brightness can't be read: {ex.Message}"); return null; }
            }
        }

        /// <summary>On the disk itself before this returns, not only in Windows' cache: the screen goes dark right after.</summary>
        private void Save(string text)
        {
            using var file = new FileStream(_file(), FileMode.Create, FileAccess.Write, FileShare.Read);
            file.Write(Encoding.ASCII.GetBytes(text));
            file.Flush(flushToDisk: true);
        }
    }
}
