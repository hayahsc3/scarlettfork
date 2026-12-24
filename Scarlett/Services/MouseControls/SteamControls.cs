using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Scarlett.Services.MouseControls
{
    /// <summary>What Steam says about a game and controllers.</summary>
    internal enum ControllerSupport
    {
        /// <summary>Nothing known (no record, or not a Steam game).</summary>
        Unknown,
        /// <summary>Steam has a record and it claims no controller support. Not proof of none: some games just don't say.</summary>
        NotListed,
        Partial,
        Full,
    }

    /// <summary>
    /// A game's controller support and whether it uses Valve's anti-cheat (VAC), from any of the three places Steam gives
    /// them: the client's own appinfo.vdf (no network), a store item (IStoreBrowseService/GetItems with include_categories)
    /// or the store's appdetails. All three carry the store page's feature categories by number.
    /// </summary>
    internal readonly record struct SteamControls(ControllerSupport Support, bool Vac)
    {
        public const int FullCategory = 28, PartialCategory = 18, VacCategory = 8;

        public static readonly SteamControls Unknown = new(ControllerSupport.Unknown, false);

        /// <summary>
        /// From an app's "common" block of appinfo.vdf, as SteamAppInfo reads it (nested dictionaries, whole numbers and
        /// text): <c>controller_support</c> "full" or "partial", and <c>category</c> with "category_28" and so on.
        /// </summary>
        public static SteamControls FromAppInfo(IReadOnlyDictionary<string, object>? common)
        {
            if (common == null) return Unknown;
            var listed = new HashSet<int>();
            bool known = false;
            if (common.TryGetValue("category", out var value) && value is IReadOnlyDictionary<string, object> categories)
            {
                known = true;
                const string prefix = "category_";
                foreach (var (key, on) in categories)
                    if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && IsOn(on)
                        && int.TryParse(key.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                        listed.Add(id);
            }
            string? said = common.TryGetValue("controller_support", out var support) ? support as string : null;
            return From(listed, said, known || !string.IsNullOrEmpty(said));
        }

        /// <summary>From one entry of GetItems' <c>store_items</c>. An item without a "categories" object says nothing.</summary>
        public static SteamControls FromStoreItem(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("categories", out var categories)
                || categories.ValueKind != JsonValueKind.Object) return Unknown;
            var listed = new HashSet<int>();
            Add("controller_categoryids");
            Add("feature_categoryids");
            return From(listed, null, known: true);

            void Add(string name)
            {
                if (!categories.TryGetProperty(name, out var ids) || ids.ValueKind != JsonValueKind.Array) return;
                foreach (var id in ids.EnumerateArray())
                    if (id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out int number)) listed.Add(number);
            }
        }

        /// <summary>From appdetails' <c>data</c>. Its <c>controller_support</c> has only been seen to say "full"; partial comes from the categories.</summary>
        public static SteamControls FromAppDetails(JsonElement data)
        {
            if (data.ValueKind != JsonValueKind.Object) return Unknown;
            var listed = new HashSet<int>();
            bool known = false;
            if (data.TryGetProperty("categories", out var categories) && categories.ValueKind == JsonValueKind.Array)
            {
                known = true;
                foreach (var category in categories.EnumerateArray())
                    if (category.ValueKind == JsonValueKind.Object && category.TryGetProperty("id", out var id)
                        && id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out int number)) listed.Add(number);
            }
            string? said = data.TryGetProperty("controller_support", out var support) && support.ValueKind == JsonValueKind.String
                ? support.GetString() : null;
            return From(listed, said, known || !string.IsNullOrEmpty(said));
        }

        private static SteamControls From(HashSet<int> listed, string? said, bool known)
        {
            if (!known) return Unknown;
            var support = listed.Contains(FullCategory) || Says("full") ? ControllerSupport.Full
                : listed.Contains(PartialCategory) || Says("partial") ? ControllerSupport.Partial
                : ControllerSupport.NotListed;
            return new(support, listed.Contains(VacCategory));

            bool Says(string word) => string.Equals(said, word, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsOn(object value) => value switch
        {
            int number => number != 0,
            long number => number != 0,
            string text => text.Length > 0 && text != "0",
            _ => false,
        };
    }
}
