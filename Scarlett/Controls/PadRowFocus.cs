using System;

namespace Scarlett.Controls
{
    /// <summary>
    /// Whether a row can take the cursor in a list (<see cref="PadRow"/>'s Selectable, on its own so a test can reach
    /// it): headings, rows switched off and facts never can. A settings list also skips a row that is blocked now; a
    /// plain list never consults the reason, as only settings rows carry one (and none is greyed out in a plain list).
    /// </summary>
    internal static class PadRowFocus
    {
        internal static bool Selectable(bool header, bool enabled, bool fact, bool settingsList, Func<string?>? blocked) =>
            !header && enabled && !fact && (!settingsList || blocked?.Invoke() == null);
    }
}