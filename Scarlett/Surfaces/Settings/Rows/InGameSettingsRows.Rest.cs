using Scarlett.Controls;
using Scarlett.Services;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → In game, last: "Rest while playing (experimental)", off by default, on the Experimental channel
    /// only (ExperimentalFeature.RestWhilePlaying). The shell reads both at each look (ShellPage.Rest.cs), so the switch
    /// takes effect at once and needs nothing else.
    /// </summary>
    internal sealed partial class InGameSettingsRows
    {
        private PadRow[] RestRows()
        {
            if (!ExperimentalFeatures.IsOn(ExperimentalFeature.RestWhilePlaying)) return [];
            var d = SettingsStore.Data;
            return
            [
                new() { Label = L10n.Get("RestWhilePlaying"), Glyph = "\uE708", Detail = L10n.Get("RestWhilePlayingDescription"),
                    IsOn = () => d.RestWhilePlaying, Adjust = _ => { d.RestWhilePlaying = !d.RestWhilePlaying; Saved(nameof(d.RestWhilePlaying)); } },
            ];
        }
    }
}
