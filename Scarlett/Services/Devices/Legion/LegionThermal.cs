using Scarlett.Services.Power;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// Fan mode on a Legion Go, experimental, through Lenovo's firmware interface only (no embedded-controller access):
    /// full speed or automatic everywhere, and on the Go S also fan-curve presets, written while Scarlett keeps the firmware
    /// in its Custom mode (LegionPower). Lenovo's own Quiet / Balanced / Performance modes are never chosen here: switching
    /// to one puts that mode's power limits back over the ones chosen per game. While a power level runs in one of them
    /// (LegionPowerLevels), Lenovo's firmware runs the fan: the choice is kept and written once Custom is back
    /// (<see cref="HeldReasonKey"/>). A curve is only offered where the fan
    /// table's scale is known (<see cref="LegionModel.FanCurveFloor"/>): on the Go 2 and the original Go it isn't yet.
    /// Like the power limits, only Scarlett's while it controls performance, as on the Ally.
    /// </summary>
    internal sealed class LegionThermal : IThermalControl
    {
        private readonly LegionModel _model;

        internal LegionThermal(LegionModel model) => _model = model;

        private bool Curves => _model.FanCurveFloor != null;

        /// <summary>The rows only show where Scarlett can control power at all (PowerService.Supported), which is the check that matters.</summary>
        public bool Available => true;
        public (string Id, string Mode, string Key)[] Choices => LegionFanChoices.For(Curves);
        public string Normalize(string? id) => LegionFanChoices.Normalize(id, Curves);
        public string KeyFor(string? id) => System.Array.Find(Choices, c => c.Id == Normalize(id)).Key;
        /// <summary>Under Scarlett's control, until the helper is the current one (the rows say so).</summary>
        public string? UnsupportedReasonKey => PowerService.ScarlettControl ? LegionLink.UnavailableReasonKey : null;
        public string DescriptionKey => Curves ? "LegionFanModeDescription" : "LegionFanModeFullSpeedOnlyDescription";
        /// <summary>A power level runs in one of Lenovo's own modes: its firmware runs the fan until a limit runs in Custom again.</summary>
        public string? HeldReasonKey => PowerService.ScarlettControl && LegionPower.LenovoModeNow ? "LegionFanSetByLenovoNote" : null;
        public string HeldValueKey => "LegionFanSetByLenovo";

        public string? Set(string? id)
        {
            if (!PowerService.ScarlettControl) return "Fan mode needs Scarlett to control performance";
            if (UnsupportedReasonKey is { } reason) return L10n.Get(reason);
            string choice = Normalize(id);
            if (Normalize(SettingsStore.Data.FanMode) == choice) return null;
            SettingsStore.Data.FanMode = choice;
            SettingsStore.Save();
            // Kept, not written, while Lenovo's mode runs the fan (a Game preset's fan mode among them): LegionPower writes
            // it once a limit runs in Custom.
            if (HeldReasonKey != null)
            {
                DebugLogger.Log($"[Legion] fan mode → {choice} (experimental), kept: Lenovo's mode runs the fan until a level runs in Custom");
                return null;
            }
            DebugLogger.Log($"[Legion] fan mode → {choice} (experimental)");
            LegionFirmware.ApplyFan(choice);
            return null;
        }
    }
}
