using Scarlett.Extensions;
using Scarlett.Models;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Times to beat for the app: the one <see cref="GameTimesStore"/>, the setting, and what a game or its page is looked
    /// up by. The file sits beside the theme catalogue's, so a <c>dev-catalogue</c> folder stands in for it too (its
    /// <c>v1\time-to-beat.json</c>), in Debug builds.
    /// </summary>
    internal static class GameTimesService
    {
        /// <summary>Where the times come from, for the credit in Updates and about.</summary>
        public const string SourcePage = "https://www.igdb.com";

        private static readonly Lazy<GameTimesStore> _store = new(() =>
        {
            var (folder, transport) = ActiveCatalogue.Reach();
            return new GameTimesStore(Path.Combine(folder, "times"), transport, metered: Updates.Connection.KnownMetered);
        });

        /// <summary>There is a file with times: until then no setting, row or credit speaks of them.</summary>
        public static bool Available => _store.Value.Available;

        /// <summary>The times came in or changed. Raised on a thread pool thread.</summary>
        public static event Action? Changed
        {
            add => _store.Value.Changed += value;
            remove => _store.Value.Changed -= value;
        }

        /// <summary>At start, once the first screen is up: reads the saved file, and looks for a newer one while the setting is on.</summary>
        public static void Start() => _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            await _store.Value.LoadAsync();
            await RefreshAsync();
        });

        /// <summary>The page is open, or the setting was turned on: the same, without the wait. At most one download a day either way.</summary>
        public static Task RefreshAsync() => SettingsStore.Data.HideTimeToBeat ? _store.Value.LoadAsync() : _store.Value.RefreshAsync();

        /// <summary>The times to show on a page: none while the setting is off, or the player turned them off for this game.</summary>
        public static GameTimes? ForPage(StoreGame? product, LibraryEntry? entry)
        {
            if (SettingsStore.Data.HideTimeToBeat || !Available) return null;
            if (entry != null && GameMetadataService.Choices.TimesOff(entry.Games.Select(g => g.Key))) return null;
            return Of(product, entry);
        }

        /// <summary>The times the file has for a game, whatever the settings say.</summary>
        public static GameTimes? Of(StoreGame? product, LibraryEntry? entry)
        {
            if (entry?.Primary is Game { IsApp: true } || product is { IsGame: false }) return null;
            var emulated = entry?.Primary is Game { Source: GameSource.Emulated } primary ? primary : null;
            return _store.Value.Find(new GameTimesQuery(emulated?.MatchName ?? product?.Title ?? entry?.Name ?? "",
                entry == null ? null : GameMetadataService.Choices.Match(entry.Games.Select(g => g.Key)),
                emulated == null ? null : emulated.Platform ?? EmuPlatforms.Other.Id,
                entry?.Games.FirstOrDefault(g => g.Source == GameSource.Steam)?.SourceId ?? entry?.Owned.FirstOrDefault(o => o.Source == GameSource.Steam)?.Id,
                GameMetadataService.XboxId(null, entry), GameMetadataService.GogId(entry), product?.SteamAppId, GameMetadataService.XboxId(product, null)));
        }
    }
}
