using Scarlett.Models;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Library
{
    /// <summary>One way to get a game: a store, its price there, and how to buy or install it.</summary>
    public sealed class StoreOffer
    {
        public GameSource Source { get; init; }
        public decimal? Price { get; set; }            // in your currency; null = unknown
        public string? PriceText { get; set; }
        public decimal? Regular { get; set; }
        private string? _regularText;
        /// <summary>The price before a discount; none when a store sends a zero for it (<see cref="StorePrice.BeforeDiscount"/>).</summary>
        public string? RegularText { get => _regularText; set => _regularText = StorePrice.BeforeDiscount(value); }
        public string? CheckoutUri { get; set; }
        public StoreItem? Item { get; set; }           // for installing (owned / Game Pass)
        public bool GamePass { get; set; }
    }

    /// <summary>A game in the unified store: listed once, with offers from every store that sells it.</summary>
    public sealed class StoreGame
    {
        public required string Key { get; init; }
        public required string Title { get; set; }
        public string? SteamAppId { get; set; }
        /// <summary>
        /// The Steam id came from a title match or the player's pick, not from Steam itself: a changed pick takes it,
        /// and the Steam price it brought, away again.
        /// </summary>
        public bool SteamIdMatched { get; set; }
        public string? WideUrl { get; set; }
        public string? HeroUrl { get; set; }
        public string? CoverUrl { get; set; }
        public string? Description { get; set; }
        public List<StoreOffer> Offers { get; } = new();
        public List<MetadataMedia> Screenshots { get; } = new();
        public List<MetadataVideo> Videos { get; } = new();
        /// <summary>Developer, year and genres, from the record the description came from.</summary>
        public GameFacts? Facts { get; set; }
        public bool Enriched { get; set; }
        /// <summary>
        /// The description and media came from the player's pick (another store's record, or none at all), so Steam's
        /// record must not replace them; prices still come from every store.
        /// </summary>
        public bool OwnDetails { get; set; }
        public bool IsHardware { get; set; }
        /// <summary>DLC, an expansion, a soundtrack or the like (<see cref="StoreProductKind"/>): search finds it, the shelves leave it out.</summary>
        public bool IsAddOn { get; set; }
        /// <summary>A game of its own, which the shelves and the featured block list: not hardware or an add-on.</summary>
        public bool IsGame => !IsHardware && !IsAddOn;
        public (GameSource Source, string? Price, int? Savings)? FeaturedDeal { get; set; }
        public string? EpicPromotion { get; set; }

        public StoreOffer? Cheapest => Offers.Where(o => o.Price != null).OrderBy(o => o.Price).FirstOrDefault()
                                       ?? Offers.FirstOrDefault(o => o.GamePass) ?? Offers.FirstOrDefault();

        public StoreOffer Offer(GameSource s)
        {
            var o = Offers.FirstOrDefault(x => x.Source == s);
            if (o == null) Offers.Add(o = new StoreOffer { Source = s });
            return o;
        }
    }
}
