using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;

namespace Scarlett.Layout
{
    /// <summary>The art an item field names, by shape: a game's art (an app's own icon too), or a friend's picture.</summary>
    internal enum ItemArt { Cover, Wide, Square, Logo, Icon, Avatar }

    /// <summary>
    /// Where the picture for one item's art field comes from, for the renderer to load through ArtworkService and its
    /// cache: a library game's art by shape (<see cref="Game"/>), or a picture a store or a service gives by its address
    /// (<see cref="Url"/>), kept in the cache under <see cref="CacheKey"/>. A layout never sees either.
    /// </summary>
    /// <param name="Title">For a store's picture: the game's name, which ArtworkService looks art up by when the address gives none.</param>
    internal sealed record ArtSource(ItemArt Kind, Game? Game = null, string? Url = null, string? CacheKey = null, string? Title = null);

    /// <summary>
    /// The focus ID of an item a list draws: the ID the screens already keep a pick by (a game's key, a Library tile's
    /// key, a store game's key or ID, a friend's key), so a list that keeps its own pick finds the same item again after
    /// its items change. Null for an item without one.
    /// </summary>
    internal static class ItemKeys
    {
        public static string? Of(object? item) => item switch
        {
            Game game => game.Key,
            LibraryTile tile => LibraryViewModel.TileKey(tile.Tag),
            StoreGame game => game.Key,
            StoreItem store => store.Id,
            Person person => person.Key,
            _ => null,
        };
    }

    /// <summary>
    /// The fields of one kind of item, as a template binds them (docs/layout-renderer.md, "Item fields"). A projection
    /// only ever gives text, a yes or no, or where the art comes from: never a file path, a launch target or an account
    /// ID to the layout. Each field is read from the item the model already holds, when a template asks for it.
    /// </summary>
    internal interface IItemProjection
    {
        /// <summary>A text field's value for <paramref name="item"/>; empty for an item of another kind or a field that isn't text.</summary>
        string Text(object? item, string field);

        /// <summary>A yes-or-no field's value for <paramref name="item"/>; false for an item of another kind.</summary>
        bool Flag(object? item, string field);

        /// <summary>The art an art field names for <paramref name="item"/>, or null when the field isn't art, the item isn't this kind or it has none.</summary>
        ArtSource? Art(object? item, string field);
    }

    /// <summary>
    /// A <see cref="Game"/>'s fields. The names and meanings are the plugin API's (GameInfo) where it has them; the text
    /// a player reads is Home's own, which the app hands in (its translated strings live with the app's resources), so
    /// this stays free of XAML and is tested.
    /// </summary>
    internal sealed class GameProjection : IItemProjection
    {
        private readonly Func<Game, string> _store, _subtitle, _lastPlayed;
        private readonly Func<Game, string?> _playTime, _badge;
        private readonly Func<Game, bool> _installed;

        /// <param name="store">The store's name as Home's source pill shows it.</param>
        /// <param name="subtitle">The game's state line as Home's hero shows it (running, suspended, or when it was played last).</param>
        /// <param name="lastPlayed">"Last played …" or "Not played yet", as Home's hero shows them for a game that isn't running.</param>
        /// <param name="playTime">Time played as the hero's pill shows it, or null when nothing is recorded.</param>
        /// <param name="badge">The Quick Resume badge ("Running", "Suspended"), or null when the game isn't in Quick Resume.</param>
        /// <param name="installed">Whether the game is installed; library games are, as GameInfo has it.</param>
        public GameProjection(Func<Game, string> store, Func<Game, string> subtitle, Func<Game, string> lastPlayed, Func<Game, string?> playTime,
            Func<Game, string?> badge, Func<Game, bool>? installed = null)
        {
            _store = store;
            _subtitle = subtitle;
            _lastPlayed = lastPlayed;
            _playTime = playTime;
            _badge = badge;
            _installed = installed ?? (_ => true);
        }

        /// <summary>The fields this projection gives, which are exactly the catalog's fields of a game.</summary>
        public static IEnumerable<string> Fields => LayoutCatalog.FieldsOf(ItemKind.Game);

        public string Text(object? item, string field)
        {
            if (item is not Game g) return "";
            return field switch
            {
                "title" => g.Name,
                "subtitle" => _subtitle(g),
                "store" => _store(g),
                "lastPlayed" => _lastPlayed(g),
                "playTime" => _playTime(g) ?? "",
                "badge" => _badge(g) ?? "",
                _ => "",
            };
        }

        public bool Flag(object? item, string field) => item is Game g && field == "installed" && _installed(g);

        public ArtSource? Art(object? item, string field)
        {
            if (item is not Game g) return null;
            return field switch
            {
                "art.cover" => new ArtSource(ItemArt.Cover, g),
                "art.wide" => new ArtSource(ItemArt.Wide, g),
                "art.square" => new ArtSource(ItemArt.Square, g),
                "art.logo" => new ArtSource(ItemArt.Logo, g),
                // An app's own icon; ArtworkService has none for a game, which is shown by its art.
                "art.icon" => new ArtSource(ItemArt.Icon, g),
                _ => null,
            };
        }
    }

    /// <summary>
    /// A tile of the Library's grid (<c>library.tiles</c>) as a game: a game's or app's tile, a title's (its copy played
    /// last), an achievements tile's game. A title with no copy installed has its name and its owned copy's art from the
    /// store; Recent unlocks and the Add tiles have a title and nothing else. The game fields are a game's
    /// (<see cref="GameProjection"/>).
    /// </summary>
    internal sealed class LibraryTileProjection : IItemProjection
    {
        private readonly GameProjection _games;
        private readonly Func<string, string> _extra;

        /// <param name="games">A game's fields, in Home's words.</param>
        /// <param name="extra">An extra tile's title by its tag (Recent unlocks, Add a game, Add an app, Add emulated games), as the grid names it.</param>
        public LibraryTileProjection(GameProjection games, Func<string, string> extra)
        {
            _games = games;
            _extra = extra;
        }

        /// <summary>The game a tile shows, or null for an extra tile or a title with no copy installed.</summary>
        public static Game? GameOf(object? item) => (item as LibraryTile)?.Tag switch
        {
            Game game => game,
            LibraryEntry entry => entry.Primary,
            AchievementTile tile => tile.Game,
            _ => null,
        };

        public string Text(object? item, string field)
        {
            if (item is not LibraryTile tile) return "";
            if (GameOf(tile) is Game game) return field == "title" && tile.Tag is LibraryEntry named ? named.Name : _games.Text(game, field);
            return (field, tile.Tag) switch
            {
                ("title", LibraryEntry entry) => entry.Name,
                ("title", string extra) => _extra(extra),
                _ => "",
            };
        }

        public bool Flag(object? item, string field)
        {
            if (item is not LibraryTile tile || field != "installed") return false;
            return tile.Tag is LibraryEntry entry ? entry.Installed : GameOf(tile) is Game game && _games.Flag(game, field);
        }

        public ArtSource? Art(object? item, string field)
        {
            if (item is not LibraryTile tile) return null;
            if (GameOf(tile) is Game game) return _games.Art(game, field);
            // A title owned in a store but not installed: its cover and wide art from that store, as the grid finds its cover.
            if (tile.Tag is not LibraryEntry { Owned.Count: > 0 } entry) return null;
            var owned = entry.Owned[0];
            return field switch
            {
                "art.cover" => new ArtSource(ItemArt.Cover, Url: owned.CoverUrl, CacheKey: $"store_{owned.Source}_{owned.Id}_cover", Title: entry.MatchName),
                "art.wide" => new ArtSource(ItemArt.Wide, Url: owned.WideUrl ?? owned.CoverUrl, CacheKey: $"store_{owned.Source}_{owned.Id}_wide", Title: entry.MatchName),
                _ => null,
            };
        }
    }

    /// <summary>
    /// A game a store sells, as the Store lists it (<see cref="StoreGame"/>) or as Game Pass does (<see cref="StoreItem"/>).
    /// The name and the art are the item's own, with the cache keys the shelves use; the price, the badge and whether it
    /// is installed are worked out by the tab (they depend on the library and the downloads), which hands them in.
    /// </summary>
    internal sealed class StoreProjection : IItemProjection
    {
        private readonly Func<object, string> _price;
        private readonly Func<object, string?> _badge;
        private readonly Func<object, bool> _installed;

        /// <param name="price">The game's price as its tile or page shows it; empty when none is known.</param>
        /// <param name="badge">What its shelf tile's badge says (a price, Installed, Owned, Coming soon…), or null for none.</param>
        /// <param name="installed">Whether a copy of it is installed.</param>
        public StoreProjection(Func<object, string> price, Func<object, string?> badge, Func<object, bool> installed)
        {
            _price = price;
            _badge = badge;
            _installed = installed;
        }

        private static bool IsStoreGame(object? item) => item is StoreGame or StoreItem { OpensList: false };

        public string Text(object? item, string field)
        {
            if (!IsStoreGame(item)) return "";
            return field switch
            {
                "title" => item switch { StoreGame g => g.Title, StoreItem s => s.Title, _ => "" },
                "price" => _price(item!),
                "badge" => _badge(item!) ?? "",
                _ => "",
            };
        }

        public bool Flag(object? item, string field) => IsStoreGame(item) && field == "installed" && _installed(item!);

        public ArtSource? Art(object? item, string field) => (item, field) switch
        {
            (StoreGame g, "art.cover") => new ArtSource(ItemArt.Cover, Url: g.CoverUrl ?? g.WideUrl, CacheKey: $"store_u_{g.Key}_cover", Title: g.Title),
            (StoreGame g, "art.wide") => new ArtSource(ItemArt.Wide, Url: g.WideUrl ?? g.HeroUrl ?? g.CoverUrl,
                CacheKey: $"store_{g.Cheapest?.Source ?? GameSource.Steam}_{g.Key}_wide", Title: g.Title),
            (StoreItem { OpensList: false } s, "art.cover") => new ArtSource(ItemArt.Cover, Url: s.CoverUrl, CacheKey: $"store_{s.Source}_{s.Id}_cover", Title: s.Title),
            (StoreItem { OpensList: false } s, "art.wide") => new ArtSource(ItemArt.Wide, Url: s.WideUrl ?? s.CoverUrl, CacheKey: $"store_{s.Source}_{s.Id}_wide", Title: s.Title),
            _ => null,
        };
    }

    /// <summary>
    /// A friend (<see cref="Person"/>): their name, the line under it as the Friends tab writes it, the game they play or
    /// played last, the service, whether they are online, and their picture from the service. Never their ID or profile.
    /// </summary>
    internal sealed class FriendProjection : IItemProjection
    {
        private readonly Func<Person, string> _status;

        /// <param name="status">The line under a friend's name, in the Friends tab's own words (playing, online, last seen).</param>
        public FriendProjection(Func<Person, string> status) => _status = status;

        public string Text(object? item, string field)
        {
            if (item is not Person p) return "";
            return field switch
            {
                "name" => p.Name,
                "status" => _status(p),
                "game" => p.ShownGame ?? "",
                "service" => p.ServiceName,
                _ => "",
            };
        }

        public bool Flag(object? item, string field) => item is Person p && field == "online" && p.Online;

        public ArtSource? Art(object? item, string field) =>
            item is Person { Avatar: string url } p && field == "art.avatar" ? new ArtSource(ItemArt.Avatar, Url: url, CacheKey: "avatar_" + p.Key) : null;
    }
}
