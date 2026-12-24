using Scarlett.Models;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>≡ Options → When Scarlett is open, per game: the choice saved in settings, read by <see cref="BehindScarlettRules"/>. UI thread.</summary>
    internal static class BehindScarlett
    {
        /// <summary>The title is a streaming app Scarlett knows, by the program it starts or was seen to run as.</summary>
        internal static bool IsStreaming(Game game) => BehindScarlettRules.IsStreaming(GameIdentity.Programs(game));

        internal static BehindScarlettChoice For(Game game) =>
            BehindScarlettRules.Read(SettingsStore.Data.GameBehindScarlett.GetValueOrDefault(game.Key), IsStreaming(game));

        internal static void Choose(Game game, BehindScarlettChoice choice)
        {
            SettingsStore.Data.GameBehindScarlett[game.Key] = BehindScarlettRules.Write(choice);
            SettingsStore.Save();
        }

        /// <summary>The game is held while Scarlett is in front of it.</summary>
        internal static bool Holds(Game game) => BehindScarlettRules.Holds(For(game), SettingsStore.Data.InGameMenuPause);

        /// <summary>The game is suspended when another starts: Settings say so, and it isn't one to keep running.</summary>
        internal static bool SuspendsOnSwitch(Game game) =>
            SettingsStore.Data.AutoSuspendOnSwitch && BehindScarlettRules.SuspendsOnSwitch(For(game));
    }
}
