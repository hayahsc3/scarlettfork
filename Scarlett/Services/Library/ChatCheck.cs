#if DEBUG
using Scarlett.Services.Downloads;
using Scarlett.Surfaces;
using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Debug builds only, and only when the player presses it (Settings → Updates and about → Troubleshooting): asks Steam
    /// and Epic once each for the list of the player's own conversations, to learn whether they answer the sign-ins Scarlett
    /// has. Read only: nothing is sent and nothing is marked read. The log gets the HTTP status and the names of the answer's
    /// fields with how many there are, never a message, a person's name, an id or a token. Asked once per run whatever the
    /// answer: no retry, no renewed sign-in, no other address.
    /// </summary>
    internal static class ChatCheck
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
        private static Task<string>? _asked;

        /// <summary>"Steam: HTTP 200. Epic: HTTP 403." A second press gives the first one's answer.</summary>
        public static Task<string> RunAsync() => _asked ??= AskAsync();

        /// <summary>What it found this run, or null.</summary>
        public static string? Result => _asked is { IsCompletedSuccessfully: true } asked ? asked.Result : null;

        private static async Task<string> AskAsync()
        {
            string steam = await SteamAsync(), epic = await EpicAsync();
            return $"Steam: {steam}. Epic: {epic}.";
        }

        private static async Task<string> SteamAsync()
        {
            if (SettingsStore.Data.LinkedSteamId is not string me) return Said("Steam", "not linked", null);
            if (SteamCommunity.TokenAtHand(me) is not string token) return Said("Steam", "no usable sign-in at hand, not asked", null);
            using var request = new HttpRequestMessage(HttpMethod.Get,
                SteamChat.Base + SteamChat.SessionsQuery + "&access_token=" + Uri.EscapeDataString(token));
            return await OnceAsync("Steam", request);
        }

        private static async Task<string> EpicAsync()
        {
            (string Token, string Account)? session = null;
            try { if (Legendary.IsInstalled) session = await EpicFriends.SessionAsync(); }
            catch (Exception ex) { return Said("Epic", $"sign-in unreadable ({ex.GetType().Name}), not asked", null); }
            if (session is not var (token, account)) return Said("Epic", "not signed in, not asked", null);
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.epicgames.dev/epic/chat/v1/public/_/users/{account}/summary");
            request.Headers.Authorization = new AuthenticationHeaderValue("bearer", token);
            return await OnceAsync("Epic", request);
        }

        private static async Task<string> OnceAsync(string service, HttpRequestMessage request)
        {
            try
            {
                using var response = await Http.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                string result = response.Headers.TryGetValues("x-eresult", out var codes) ? $", Steam result {string.Join(",", codes)}" : "";
                return Said(service, $"HTTP {(int)response.StatusCode}{result}", XboxMessageData.Shape(body));
            }
            catch (Exception ex) { return Said(service, $"no answer ({ex.GetType().Name})", null); }
        }

        private static string Said(string service, string outcome, string? shape)
        {
            DebugLogger.Log($"[ChatCheck] {service}: {outcome}{(shape != null ? ", answer " + shape : "")}");
            return outcome;
        }
    }
}
#endif
