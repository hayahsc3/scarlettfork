#if DEBUG
using System;
using System.IO;

namespace Scarlett.Services.Drivers
{
    /// <summary>
    /// Development only, Debug builds: a file named dev-drivers in LocalState stands in for a Legion Go 2's drivers, to look
    /// at the Drivers page on a PC without them. It holds one word: "newest", "noanswer", "offer", "fetching", "ready",
    /// "installed", "unchanged", "putback", "restarted" or "problem". Nothing is asked, downloaded or installed then.
    /// Read at every check.
    /// </summary>
    internal static partial class DriverUpdates
    {
        private static string? _pretend = ReadPretend();

        private static string? ReadPretend()
        {
            try
            {
                string file = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-drivers");
                return File.Exists(file) ? File.ReadAllText(file).Trim().ToLowerInvariant() : null;
            }
            catch { return null; }
        }

        private static bool Pretend()
        {
            if ((_pretend = ReadPretend()) is not { } state) return false;
            const string old = "32.0.23033.5002", next = "32.0.32044.3010";
            var gpu = new InstalledDevice("PCI\\PRETEND", "AMD Radeon(TM) Graphics", "DISPLAY", old, new[] { "PCI\\VEN_1002&DEV_150E&REV_C7" }, "oem42.inf", new DateTime(2026, 6, 24), 0);
            DriverPackage Vga(string version, int month) => new(DriverSource.Lenovo, DriverKind.Graphics, "AMD VGA Driver", version, new DateTime(2026, month, 7, 12, 0, 0, DateTimeKind.Utc),
                "https://download.lenovo.com/pretend.exe", new string('0', 64), 1240L << 20, "/S", true, Array.Empty<string>());
            var offer = new DriverOffer(Vga(next, 12), gpu);
            var kept = new KeptDriver("pretend", "AMD VGA Driver", "AMD Radeon(TM) Graphics", old, next, DateTime.Now, gpu.InstanceId);
            Graphics = gpu;
            AmdSoftwareVersion = "10.25.30167";
            MakerAnswered = state != "noanswer";
            WindowsUpdateAnswered = true;
            GraphicsListed = Vga(old, 12);
            Offers = Array.Empty<DriverOffer>();
            AfterRestart = Array.Empty<DriverAfterRestart>();
            States.Clear();
            _finished.Clear();
            RestartPending = false;
            _fetching = null;
            _pretendKept = Array.Empty<KeptDriver>();
            Status = MakerAnswered ? State.UpToDate : State.Failed;
            switch (state)
            {
                case "offer" or "fetching" or "ready" or "unchanged" or "putback":
                    Offers = new[] { offer };
                    Status = State.Available;
                    if (state == "fetching") _fetching = offer.Key;
                    if (state == "unchanged") States[offer.Key] = new(InstallStep.Failed, Result: DriverScriptResult.Unchanged, Now: old);
                    if (state == "putback")
                    {
                        States[offer.Key] = new(InstallStep.Failed, Result: DriverScriptResult.EarlierPutBack, Now: old);
                        _pretendKept = new[] { kept };
                    }
                    break;
                case "installed":
                    _finished.Add(offer);
                    States[offer.Key] = new(InstallStep.NeedsRestart, Result: DriverScriptResult.Installed, Now: old);
                    RestartPending = true;
                    _pretendKept = new[] { kept };
                    break;
                case "restarted" or "problem":
                    Graphics = gpu with { Version = next, Made = new DateTime(2026, 11, 18) };
                    GraphicsListed = Vga(next, 12);
                    AfterRestart = new[] { new DriverAfterRestart("AMD VGA Driver", gpu.InstanceId, state == "problem" ? DriverVerdict.Problem : DriverVerdict.Running, next, state == "problem" ? kept : null) };
                    _pretendKept = new[] { kept };
                    break;
            }
            SettingsStore.Data.DriversCheckedAt = DateTime.UtcNow;
            DebugLogger.Log($"[Dev] drivers shown as '{state}', whatever this PC has");
            return true;
        }

        private static KeptDriver[] _pretendKept = Array.Empty<KeptDriver>();
    }
}
#endif
