using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    // The built-in controls off while another controller is connected (ExternalControllerSwitch), where the device has
    // built-in controls Scarlett can switch: on the Adjust page under the picture, after the touchpad. One setting for the
    // device, the same in every map; the Command Center tile changes it for one connection only.
    internal sealed partial class ControllerPages
    {
        /// <summary>The Adjust page's Other controllers section: one On / Off row (setting.changed for the switch to follow).</summary>
        private static IEnumerable<PadRow> OtherControllerRows()
        {
            if (!ExternalControllerSwitch.Available) yield break;
            var d = SettingsStore.Data;
            yield return PadRow.Section(L10n.Get("OtherControllers"));
            yield return new PadRow
            {
                Label = L10n.Get("BuiltInControlsOffForOtherController"),
                PreviewDetail = L10n.Get("BuiltInControlsOffForOtherControllerDescription"),
                IsOn = () => d.BuiltInControlsOffForOtherController,
                Note = () => L10n.Get("BuiltInControlsOffForOtherControllerNote"),
                Adjust = _ =>
                {
                    d.BuiltInControlsOffForOtherController = !d.BuiltInControlsOffForOtherController;
                    SettingsRowsBase.Saved(nameof(ScarlettSettingsData.BuiltInControlsOffForOtherController));
                },
            };
        }
    }
}
