using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    internal static partial class SteamCommunity
    {
        // Holds the steamcommunity.com sign-in from Scarlett's Steam link, when there is one (see UseSession).
        private static readonly CookieContainer Cookies = new();
        private static readonly HttpClient Http = new(new HttpClientHandler { CookieContainer = Cookies, UseCookies = true }) { Timeout = TimeSpan.FromSeconds(15) };
        private static readonly Regex RecentGame = new(@"class=""recent_game"".*?class=""game_info_details"">\s*(?<details>.*?)</div>.*?class=""game_name""\s*>\s*<a[^>]*>(?<name>[^<]+)</a>", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex LastPlayed = new(@"last played on (?<date>[^<\r\n]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>True once a signed-in steamcommunity.com session is in use.</summary>
        public static bool HasSession { get; private set; }

        /// <summary>Uses Steam's sign-in cookies, so friends' pages show what they show you as a friend.</summary>
        public static void UseSession(IEnumerable<Cookie> cookies)
        {
            foreach (var cookie in cookies)
                try { Cookies.Add(cookie); } catch (CookieException) { }
            Cookies.Add(new Cookie("Steam_Language", "english", "/", "steamcommunity.com"));
            HasSession = Cookies.GetCookies(new Uri("https://steamcommunity.com/")).Any(c => c.Name == "steamLoginSecure");
            _good = null; // the sign-in may have changed: work the token out again
        }

        // ── Whether the sign-in still holds ───────────────────────────────

        /// <summary>The linked account's web sign-in, as Steam last answered this run (Settings → Accounts shows it).</summary>
        public static SteamSignInState SignIn { get; private set; }

        /// <summary>Goes up when the player signs in again: an answer asked for before that is about the old sign-in.</summary>
        public static int SignInCount { get; private set; }

        /// <summary>Takes in what Steam answered (null: nothing usable). True when the state changed.</summary>
        public static bool NoteSignIn(bool? signedIn)
        {
            var before = SignIn;
            SignIn = SteamSignInCheck.Next(before, signedIn);
            if (SignIn == before) return false;
            DebugLogger.Log($"[Steam] web sign-in: {SignIn}");
            return true;
        }

        /// <summary>
        /// Settles whether the linked account is still signed in: a usable token at hand says so; without one the sign-in
        /// is renewed (<see cref="RenewSession"/>), which notes Steam's answer. An expired sign-in isn't cleared by a token
        /// that only looks valid: Steam may have ended it early.
        /// </summary>
        public static async Task<SteamSignInState> CheckSignInAsync(string linkedId)
        {
            if (SignIn != SteamSignInState.Expired && HasUsableToken(linkedId)) NoteSignIn(true);
            else await RenewAsync();
            return SignIn;
        }

        /// <summary>The player has just signed in again: what was known of the old sign-in no longer counts.</summary>
        public static void SignedInAgain()
        {
            SignInCount++;
            SignIn = SteamSignInState.Unknown;
            _good = null;
            lock (RenewGate) { _renewedAt = long.MinValue; _renewedToken = null; }
        }

        private static readonly Regex WebApiToken = new(@"(?:loyalty_)?webapi_token(?:&quot;|"")\s*:\s*(?:&quot;|"")(?<token>[A-Za-z0-9._\-]+)", RegexOptions.Compiled);

        /// <summary>
        /// Every game the account owns (app id and name), from Steam's Web API with the token Steam's own pages use when
        /// you're signed in. Steam's games page is a React app now: it carries no list of its own, and its XML version is
        /// gone. Needs Scarlett's Steam sign-in; null without one, or when Steam doesn't hand out a token.
        /// </summary>
        public static async Task<List<(string AppId, string Name)>?> OwnedGamesAsync(string userId)
        {
            if (!HasSession) return null;
            try
            {
                var result = await WebApiAsync(userId, token => new HttpRequestMessage(HttpMethod.Get,
                    "https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?include_appinfo=true&include_played_free_games=true"
                    + $"&steamid={userId}&access_token={Uri.EscapeDataString(token)}"));
                if (result.Status != WebApiStatus.Ok)
                {
                    DebugLogger.Log(result.Status == WebApiStatus.NotSignedIn
                        ? "[Steam] owned games: no Web API token from the signed-in session"
                        : $"[Steam] owned games failed: {result.Detail}");
                    return null;
                }
                var list = ParseOwnedGames(result.Body!);
                if (list == null) DebugLogger.Log("[Steam] owned games: the Web API returned no games");
                return list;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Steam] owned games failed: {ex.GetType().Name} {ex.Message}");
                return null;
            }
        }

        // ── The Web API token ─────────────────────────────────────────────

        internal enum WebApiStatus { Ok, NotSignedIn, Unauthorized, HttpError, Failed }

        /// <summary>A Web API call's outcome. Detail is for logs: it never holds the token or the URL.</summary>
        internal sealed record WebApiResult(WebApiStatus Status, int HttpStatus, string? Body, string Detail);

        /// <summary>
        /// Set by the shell: loads a steamcommunity.com page in Scarlett's browser so Steam renews its sign-in (only a real
        /// page load does: the renewal cookie lives in that browser), reads the cookies again with <see cref="UseSession"/>,
        /// and returns the token /chat/clientjstoken gave, if any.
        /// </summary>
        public static Func<Task<string?>>? RenewSession { get; set; }

        /// <summary>Where the last token handed out came from, and how long it had left. For logs; never the token.</summary>
        public static string? TokenSource { get; private set; }
        public static string TokenState { get; private set; } = "missing";

        private static readonly object RenewGate = new();
        private static Task<string?>? _renewing;
        private static long _renewedAt = long.MinValue;

        /// <summary>The token the last renewal gave, for callers that come just after it (see RenewAsync).</summary>
        private static string? _renewedToken;

        /// <summary>The last token Steam accepted. Reused while it is valid, so a call doesn't work the token out again.</summary>
        private sealed record GoodToken(string UserId, string Token);
        private static volatile GoodToken? _good;

        /// <summary>
        /// A Web API call with the signed-in session's token. Without a usable token, or when Steam answers 401/403, the
        /// session is renewed once (through <see cref="RenewSession"/>) and the call made once more.
        /// </summary>
        public static async Task<WebApiResult> WebApiAsync(string userId, Func<string, HttpRequestMessage> request, CancellationToken ct = default)
        {
            bool renewed = false;
            string? token = await WebApiTokenAsync(userId);
            if (token == null)
            {
                renewed = true;
                token = await TokenAfterRenewingAsync(userId);
            }
            if (token == null) return new(WebApiStatus.NotSignedIn, 0, null, "no usable Web API token");
            var result = await SendAsync(request(token), ct);
            if (result.Status == WebApiStatus.Unauthorized && !renewed)
            {
                _good = null;
                DebugLogger.Log($"[Steam] the Web API refused the token ({result.HttpStatus}); renewing the Steam sign-in");
                token = await TokenAfterRenewingAsync(userId);
                if (token == null) return new(WebApiStatus.NotSignedIn, result.HttpStatus, null, "the token was refused and no new one came");
                result = await SendAsync(request(token), ct);
            }
            if (result.Status == WebApiStatus.Unauthorized) _good = null;
            else if (result.Status == WebApiStatus.Ok) _good = new(userId, token);
            return result;
        }

        /// <summary>
        /// Whether a usable Web API token for this account is at hand without asking Steam or renewing the sign-in: the one
        /// Steam last accepted, or the sign-in cookie's. For checks that run every minute, which mustn't load pages.
        /// </summary>
        public static bool HasUsableToken(string userId) => TokenAtHand(userId) != null;

        /// <summary>The token <see cref="HasUsableToken"/> speaks of, or null.</summary>
        internal static string? TokenAtHand(string userId)
        {
            var now = DateTimeOffset.UtcNow;
            if (_good is { } good && good.UserId == userId && SteamWebToken.Usable(good.Token, now)) return good.Token;
            foreach (Cookie c in Cookies.GetCookies(new Uri("https://steamcommunity.com/")))
                if (c.Name == "steamLoginSecure" && SteamWebToken.FromCookie(c.Value, userId) is string jwt && SteamWebToken.Usable(jwt, now)) return jwt;
            return null;
        }

        /// <summary>
        /// What Steam's chat logs on with, for this account: asked with the sign-in cookies, and once more after renewing the
        /// sign-in when Steam says nobody is signed in. Null when there is no sign-in to use. Never logged, kept or reused.
        /// </summary>
        internal static async Task<SteamLogon?> ChatLogonAsync(string userId, CancellationToken ct)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0) await RenewAsync().WaitAsync(ct);
                else if (!HasSession) continue;
                using var response = await Http.GetAsync("https://steamcommunity.com/chat/clientjstoken", ct);
                int status = (int)response.StatusCode;
                if (status is 401 or 403 or 429) throw new Scarlett.Surfaces.ChatRefusedException(status == 429 ? Scarlett.Surfaces.ChatStop.TooMuch : Scarlett.Surfaces.ChatStop.Refused, $"Steam chat sign-in: {status}");
                if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Steam chat sign-in: {status}", null, response.StatusCode);
                var logon = SteamChatData.ParseLogon(await response.Content.ReadAsStringAsync(ct));
                DebugLogger.Log($"[Steam] chat sign-in: {(logon == null ? "none given" : logon.SteamId == userId ? "given" : "for another account, not used")}");
                if (logon != null) return logon.SteamId == userId ? logon : null;
            }
            return null;
        }

        private static async Task<WebApiResult> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using (request)
            {
                try
                {
                    using var response = await Http.SendAsync(request, ct);
                    var body = await response.Content.ReadAsStringAsync(ct);
                    int code = (int)response.StatusCode;
                    if (code is 401 or 403) return new(WebApiStatus.Unauthorized, code, null, $"HTTP {code}");
                    if (!response.IsSuccessStatusCode) return new(WebApiStatus.HttpError, code, body, $"HTTP {code}");
                    // Service methods answer 200 and put Steam's own result code in a header; 1 is OK.
                    if (response.Headers.TryGetValues("x-eresult", out var results) && results.FirstOrDefault() is string eresult && eresult != "1")
                        return new(WebApiStatus.HttpError, code, body, $"HTTP {code}, Steam result {eresult}");
                    return new(WebApiStatus.Ok, code, body, $"HTTP {code}");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.IO.IOException)
                {
                    return new(WebApiStatus.Failed, 0, null, ex is TaskCanceledException ? "timed out" : ex.GetType().Name);
                }
            }
        }

        private static async Task<string?> TokenAfterRenewingAsync(string userId)
        {
            string? fromChat = await RenewAsync();
            var token = await WebApiTokenAsync(userId);
            if (token == null && SteamWebToken.Usable(fromChat, DateTimeOffset.UtcNow)) token = Note("Steam Community chat", fromChat!);
            return token;
        }

        /// <summary>One renewal at a time: callers that arrive while one runs share it.</summary>
        private static Task<string?> RenewAsync()
        {
            lock (RenewGate)
            {
                if (RenewSession == null) return Task.FromResult<string?>(null);
                if (_renewing != null) return _renewing;
                // A renewal loads pages in a browser: when one has just run, another won't change the answer.
                if (_renewedAt != long.MinValue && Environment.TickCount64 - _renewedAt < 60_000) return Task.FromResult(_renewedToken);
                return _renewing = RunRenewalAsync(RenewSession);
            }
        }

        private static async Task<string?> RunRenewalAsync(Func<Task<string?>> renew)
        {
            string? token = null;
            await Task.Yield(); // _renewing is set before this can finish
            try
            {
                DebugLogger.Log("[Steam] renewing the Steam sign-in in Scarlett's browser");
                return token = await renew();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Steam] renewing the Steam sign-in failed: {ex.GetType().Name}");
                return null;
            }
            finally { lock (RenewGate) { _renewing = null; _renewedAt = Environment.TickCount64; _renewedToken = token; } }
        }

        private static string Note(string source, string token)
        {
            TokenSource = source;
            TokenState = SteamWebToken.Describe(token, DateTimeOffset.UtcNow);
            DebugLogger.Log($"[Steam] Web API token from {source} ({TokenState})");
            return token;
        }

        /// <summary>
        /// The signed-in session's Web API token, only when it is valid for a while yet: from the sign-in cookie, the games
        /// page, or the store's config endpoint. An expired one is never used: they last about a day, and only a page
        /// load in Scarlett's browser renews them (see <see cref="RenewSession"/>).
        /// </summary>
        private static async Task<string?> WebApiTokenAsync(string userId)
        {
            var now = DateTimeOffset.UtcNow;
            if (_good is { } good && good.UserId == userId && SteamWebToken.Usable(good.Token, now)) return good.Token;
            // The sign-in cookie is "<steam id>||<access token>": the token works with the Web API as it is.
            foreach (Cookie c in Cookies.GetCookies(new Uri("https://steamcommunity.com/")))
                if (c.Name == "steamLoginSecure" && SteamWebToken.FromCookie(c.Value, userId) is string jwt)
                {
                    if (SteamWebToken.Usable(jwt, now)) return Note("the sign-in cookie", jwt);
                    TokenSource = "the sign-in cookie";
                    TokenState = SteamWebToken.Describe(jwt, now);
                    DebugLogger.Log($"[Steam] the sign-in cookie's token isn't usable ({TokenState})");
                }

            try
            {
                var page = await Http.GetStringAsync($"https://steamcommunity.com/profiles/{userId}/games/?tab=all&l=english");
                if (WebApiToken.Match(page) is { Success: true } m && SteamWebToken.Usable(m.Groups["token"].Value, now))
                    return Note("the games page", m.Groups["token"].Value);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { DebugLogger.Log($"[Steam] games page unavailable: {ex.GetType().Name}"); }

            try
            {
                // The store hands it out too. Steam's sign-in cookie is the same for both sites, so offer it to the store.
                foreach (Cookie c in Cookies.GetCookies(new Uri("https://steamcommunity.com/")))
                    if (c.Name is "steamLoginSecure" or "sessionid")
                        try { Cookies.Add(new Cookie(c.Name, c.Value, "/", "store.steampowered.com") { Secure = true }); } catch (CookieException) { }
                var config = await Http.GetStringAsync("https://store.steampowered.com/pointssummary/ajaxgetasyncconfig");
                if (!config.TrimStart().StartsWith("{")) { DebugLogger.Log("[Steam] the store isn't signed in"); return null; }
                using var doc = System.Text.Json.JsonDocument.Parse(config);
                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == System.Text.Json.JsonValueKind.Object
                    && data.TryGetProperty("webapi_token", out var t) && t.GetString() is { Length: > 0 } token)
                {
                    if (SteamWebToken.Usable(token, now)) return Note("the store", token);
                    DebugLogger.Log($"[Steam] the store's token isn't usable ({SteamWebToken.Describe(token, now)})");
                    return null;
                }
                DebugLogger.Log($"[Steam] the store gave no Web API token (success={(doc.RootElement.TryGetProperty("success", out var ok) ? ok.ToString() : "?")})");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                DebugLogger.Log($"[Steam] the store's token unavailable: {ex.GetType().Name}");
            }
            return null;
        }

        /// <summary>
        /// The game a friend played most recently, from their profile. Steam shows this to friends by default, so it
        /// needs a signed-in session; without one, or when the friend hides it, the result is null.
        /// </summary>
        public static async Task<(string Game, DateTimeOffset? When)?> RecentGameAsync(string friendId)
        {
            var html = await Http.GetStringAsync($"https://steamcommunity.com/profiles/{friendId}/?l=english");
            var match = RecentGame.Match(html);
            if (!match.Success) return null;
            string game = WebUtility.HtmlDecode(match.Groups["name"].Value).Trim();
            DateTimeOffset? when = null;
            var details = match.Groups["details"].Value;
            if (details.Contains("Currently In-Game", StringComparison.OrdinalIgnoreCase)) when = DateTimeOffset.UtcNow;
            else if (LastPlayed.Match(details) is { Success: true } lp)
            {
                var text = WebUtility.HtmlDecode(lp.Groups["date"].Value).Trim().TrimEnd('.');
                var formats = new[] { "d MMM", "d MMM, yyyy", "d MMM yyyy", "MMM d", "MMM d, yyyy" };
                if (DateTime.TryParseExact(text, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var date))
                {
                    if (date > DateTime.Now.AddDays(1)) date = date.AddYears(-1); // "30 Dec" seen in January
                    when = new DateTimeOffset(date.Date.AddHours(12));
                }
            }
            return (game, when);
        }

        /// <summary>The account last read, for a moment the file can't be: Steam writes it anew at each sign-in.</summary>
        private static volatile string? _localUser;

        /// <summary>The Steam account last used on this PC; null without one, or when its file has never been readable.</summary>
        public static string? LocalUserId()
        {
            if (GameSources.SteamPath() is not string path) return null;
            var file = Path.Combine(path, "config", "loginusers.vdf");
            if (!File.Exists(file)) return null;
            try
            {
                if (!TryLocalUser(File.ReadAllText(file), out string? user)) return _localUser; // caught half written
                return _localUser = user;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return _localUser; }
        }

        /// <summary>Reads what the account exposes on its public Steam Community friends page.</summary>
        public static async Task<IReadOnlyList<Friend>?> FriendsAsync(string userId)
        {
            var html = await Http.GetStringAsync($"https://steamcommunity.com/profiles/{userId}/friends/");
            return ParseFriends(html);
        }
    }
}
