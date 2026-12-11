using Scarlett.Services.Power;
using System;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The Legion Go line-up's power button light, on or off, switched the way Legion Space switches it
    /// (<see cref="LegionLight"/>). Experimental: seen on a Go 2 only. Read whenever the firmware can be asked (at start, when
    /// the helper answers again, after a wake), so the row shows the light as it is. Written only once the user switched it
    /// on this device (ScarlettSettingsData.PowerButtonLightSetOn); after that the choice is written again at those moments
    /// when the light reads otherwise, since it isn't known whether the firmware keeps it across a restart or sleep. Every
    /// call goes through <see cref="LegionLink"/>, on its queue; the helper takes "light" from protocol
    /// <see cref="LegionHelperProtocol.LightVersion"/>, so an older one waits for the handoff to renew it.
    /// </summary>
    internal sealed class LegionPowerLight : IPowerLight
    {
        /// <summary>What the light read last: -1 unknown, 0 off, 1 on.</summary>
        private volatile int _reported = -1;
        private volatile bool _absent;
        private bool _started;

        /// <summary>This handheld's name (IHandheld.Name), the marker that the user switched the light here.</summary>
        private static string Device => Handheld.Current.Name;

        public event Action? Changed;

        public string? NoteKey => "LegionPowerButtonLightNote";

        // Legion Space sets the light itself while it is in control, and the helper is only there while Scarlett is.
        public string? UnavailableReasonKey => !PowerService.ScarlettControl ? "NeedsScarlettPerformanceControl"
            : LegionLink.UnavailableReasonKeyFor(LegionHelperProtocol.LightVersion);

        public bool Absent => _absent;

        public bool? Reported => _reported switch { 0 => false, 1 => true, _ => null };

        public bool? Chosen
        {
            get
            {
                var d = SettingsStore.Data;
                return d.PowerButtonLightSetOn == Device ? d.PowerButtonLight : null;
            }
        }

        public void Start()
        {
            if (_started) return;
            _started = true;
            LegionLink.Reachable += () => Check("the firmware answers");
            LegionLink.FirmwareEvent += (kind, value) =>
            {
                if (kind != "resume") return;
                // A moment for the firmware to finish waking, as the power limit gives it (LegionPower).
                _ = Task.Delay(3000).ContinueWith(_ => Check("resume from sleep"), TaskScheduler.Default);
            };
            // The firmware may be reachable already (Scarlett calls it itself, or the helper answered before this ran).
            if (LegionLink.Ready) Check("start");
        }

        public void Set(bool on)
        {
            if (UnavailableReasonKey != null) return;
            var d = SettingsStore.Data;
            d.PowerButtonLight = on;
            d.PowerButtonLightSetOn = Device;
            SettingsStore.Save();
            // Shown at once; the read back that follows the write puts the light's own state in its place.
            _reported = on ? 1 : 0;
            RaiseChanged();
            DebugLogger.Log($"[Legion] power button light → {Name(on)} (experimental)");
            LegionLink.Queue(() =>
            {
                if (LegionLink.Kind == LegionLinkKind.Preview) { DebugLogger.Log($"[Legion] preview: would switch the power button light {Name(on)}"); return; }
                Take(LegionLink.Call(LegionLight.Request(on)), $"power button light {Name(on)}");
            });
        }

        /// <summary>Read the light, on the queue, and write the choice made here again where it reads otherwise.</summary>
        private void Check(string why) => LegionLink.Queue(() =>
        {
            if (LegionLink.Kind == LegionLinkKind.Preview) return;
            if (LegionLink.UnavailableReasonKeyFor(LegionHelperProtocol.LightVersion) != null)
            {
                if (LegionLink.Kind == LegionLinkKind.Helper) DebugLogger.Log($"[Legion] power button light not read ({why}): the helper is an older one, until the handoff renews it");
                return;
            }
            if (!Take(LegionLink.Call(LegionLight.Request(null)), $"power button light read ({why})")) return;
            if (Chosen is not bool wanted || Reported is not bool now || now == wanted) return;
            // Only Scarlett's to write while it controls the device: Legion Space has its own setting.
            if (!PowerService.ScarlettControl) return;
            DebugLogger.Log($"[Legion] power button light reads {Name(now)}, set {Name(wanted)} here: written again ({why})");
            Take(LegionLink.Call(LegionLight.Request(wanted)), $"power button light {Name(wanted)} again");
        });

        /// <summary>An answer to "light", logged: what the light reads now, kept. True when it said.</summary>
        private bool Take(string? answer, string what)
        {
            DebugLogger.Log($"[Legion] {what}: {answer ?? "no answer"}");
            bool absent = LegionLight.Missing(answer);
            bool? on = LegionLight.PowerOf(answer);
            int reported = on is bool read ? (read ? 1 : 0) : _reported;
            bool changed = absent != _absent || reported != _reported;
            _absent = absent;
            _reported = reported;
            if (changed) RaiseChanged();
            return on != null;
        }

        private void RaiseChanged()
        {
            try { Changed?.Invoke(); }
            catch (Exception ex) { DebugLogger.Log($"[Legion] power button light change not handled: {ex.GetType().Name} {ex.Message}"); }
        }

        private static string Name(bool on) => on ? "on" : "off";
    }
}
