using System;
using System.Text.Json;

namespace Scarlett.Services.Library
{
    /// <summary>What is known of the linked Steam account's web sign-in. Unknown until Steam has answered this run.</summary>
    internal enum SteamSignInState { Unknown, SignedIn, Expired }

    /// <summary>
    /// Whether Steam's web sign-in has expired, from what its pages answer in Scarlett's browser. Only Steam saying "not
    /// signed in" counts, after a page load that would have renewed the sign-in: no network, a timeout or an error page
    /// says nothing about it. No WinUI here.
    /// </summary>
    internal static class SteamSignInCheck
    {
        /// <summary>The chat token page's logged_in, or null when the page isn't that answer (an error page, no network).</summary>
        public static bool? LoggedIn(string? body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("logged_in", out var value)) return null;
                return value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
            }
            catch (JsonException) { return null; }
        }

        /// <summary>
        /// A renewal's outcome: the chat token page asked first, then the page that renews the sign-in, then the chat token
        /// page again. True: signed in. False: Steam said no even after that page loaded. Null: not known.
        /// </summary>
        public static bool? AfterRenewing(bool? first, bool renewingPageLoaded, bool? second)
        {
            if (second == true || (second == null && first == true)) return true;
            return second == false && renewingPageLoaded ? false : null;
        }

        /// <summary>The state after an answer. No answer changes nothing.</summary>
        public static SteamSignInState Next(SteamSignInState before, bool? signedIn) => signedIn switch
        {
            true => SteamSignInState.SignedIn,
            false => SteamSignInState.Expired,
            null => before,
        };
    }

    /// <summary>The notice that the sign-in has expired: once a run, from the first time Steam's answer is known.</summary>
    internal sealed class SteamExpiryNotice
    {
        private bool _settled;

        /// <summary>True when the notice is to be shown now.</summary>
        public bool Take(SteamSignInState state)
        {
            if (_settled || state == SteamSignInState.Unknown) return false;
            _settled = true;
            return state == SteamSignInState.Expired;
        }
    }
}
