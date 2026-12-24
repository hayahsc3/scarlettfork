using Scarlett.Models;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// How the game page (and the loading screen, which is the same page) follows Home's look: Settings → Appearance → Game
    /// logos and Minimal UI.
    /// </summary>
    internal static class GamePageLook
    {
        /// <summary>The page's title is the game's logo when it has one; otherwise always its name.</summary>
        public static bool ShowsLogo(ScarlettSettingsData settings) => !settings.HideHomeGameLogos;

        /// <summary>
        /// The copies named in a pill over the title ("Steam · Installed"): the ones you have. None with Minimal UI, as Home
        /// drops its source pill then: the store picker and the status line say the same.
        /// </summary>
        public static IEnumerable<GameCopy> Pills(IEnumerable<GameCopy> copies, ScarlettSettingsData settings) =>
            settings.MinimalHomeUi ? Enumerable.Empty<GameCopy>() : copies.Where(copy => copy.State != CopyState.NotOwned);

        /// <summary>A change of this setting (setting.changed) shows on an open page.</summary>
        public static bool Follows(string setting) =>
            setting is nameof(ScarlettSettingsData.HideHomeGameLogos) or nameof(ScarlettSettingsData.MinimalHomeUi);
    }
}
