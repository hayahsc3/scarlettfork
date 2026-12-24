using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Devices;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → In game on a living-room PC while Windows' Xbox mode is on: a line under the setting that gives the
    /// controller's Xbox button to Scarlett (Menu button, or "Open Quick access instead of Game Bar") says that Windows can
    /// still open Game Bar with it there, and Leave Xbox mode comes under it (LivingRoomXboxButton.XboxModeKeepsGameBar).
    /// Both go when Xbox mode does.
    /// </summary>
    internal sealed partial class InGameSettingsRows
    {
        /// <summary>Xbox mode as last read: when the rows first ask, then on each change Windows reports. UI thread.</summary>
        private bool? _xboxModeOn;

        private bool XboxModeOn => _xboxModeOn ??= XboxMode.IsOn;

        /// <summary>A living-room PC's Xbox button can open Quick access: on the Experimental channel only (MainWindow).</summary>
        private static bool PcXboxButton =>
            DeviceProfile.IsLivingRoom && ExperimentalFeatures.IsOn(ExperimentalFeature.PcXboxButtonQuickAccess);

        private void RegisterXboxModeNote() =>
            Host.Lifetime.On(() => XboxMode.Changed += OnXboxModeChanged, () => XboxMode.Changed -= OnXboxModeChanged, "XboxMode.Changed");

        /// <summary>Raised on a thread of Windows': reads the state there; the rows are built again only when it changed.</summary>
        private void OnXboxModeChanged()
        {
            bool on = XboxMode.IsOn;
            _dispatcher.TryEnqueue(() =>
            {
                if (_xboxModeOn == on) return;
                _xboxModeOn = on;
                if (DeviceProfile.IsLivingRoom) Settings.Rebuild();
            });
        }

        /// <summary>Whether the note belongs under the setting that gives the Xbox button this role: the button has it now, and Xbox mode is on.</summary>
        private bool XboxModeKeepsGameBar(LivingRoomXboxRole setting)
        {
            if (!DeviceProfile.IsLivingRoom) return false; // elsewhere Xbox mode is where Scarlett lives
            var d = SettingsStore.Data;
            var role = LivingRoomXboxButton.Role(d.XboxButtonMenu, PcXboxButton && d.QuickAccessReplacesGameBar);
            return role == setting && LivingRoomXboxButton.XboxModeKeepsGameBar(livingRoom: true, role, XboxModeOn);
        }

        private string? XboxModeNote(LivingRoomXboxRole setting) =>
            !XboxModeKeepsGameBar(setting) ? null
            : L10n.Get(setting == LivingRoomXboxRole.Menu ? "XboxModeKeepsGameBarMenu" : "XboxModeKeepsGameBarQuickAccess");

        /// <summary>Leave Xbox mode, indented under the setting while its note shows; Windows asks the user itself.</summary>
        private IEnumerable<PadRow> LeaveXboxModeRows(LivingRoomXboxRole setting)
        {
            if (!XboxModeKeepsGameBar(setting)) yield break;
            yield return new()
            {
                Label = L10n.Get("LeaveXboxMode"), Glyph = "\uE7F4", Indent = true,
                Detail = L10n.Get("LeaveXboxModeDescription"),
                Invoke = () => _ = DesktopMode.LeaveXboxModeAndStayUpAsync(),
            };
        }
    }
}
