using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces.Themes;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    internal sealed partial class SignInPanels
    {
        /// <summary>Linking a Steam account, from Settings: Steam's sign-in page in Scarlett's browser.</summary>
        internal void OpenSteamSignIn()
        {
            if (_settings.Active is not { } settings || ThemePreview.Holds(PreviewGate.SignIn)) return;
            var panel = new PadPanel(PanelSide.Full, "Steam", L10n.Get("LinkSteamAccount"));
            panel.List.Visibility = Visibility.Collapsed;
            panel.Extra = AccountSignIn.SteamBrowser(steamId =>
            {
                if (_settings.Active != settings || settings.ActivePage != panel) return;
                panel.Back?.Invoke();
                if (steamId == null)
                {
                    _host.ShowToast(L10n.Get("SteamAccountWasntLinkedTrySigningInAgain"), NoticeKind.Error);
                    return;
                }

                SettingsStore.Data.LinkedSteamId = steamId;
                SettingsStore.Save();
                // The new sign-in replaces an expired one in this run: friends, then the library, are read with it.
                SteamCommunity.SignedInAgain();
                settings.Refresh();
                _libraryFeed.SteamSignedInAgain();
                _friendsFeed.SteamSignedInAgain();
                _ = _friendsFeed.RefreshAsync();
                _host.ShowToast(L10n.Get("SteamAccountLinked"));
            });
            _settings.OpenPage(panel, L10n.Get("LinkSteamAccount"), wide: true);
        }

        // One for the run, not for each page the shell builds: a new theme doesn't say it again.
        private static readonly SteamExpiryNotice ExpiryNotice = new();

        /// <summary>
        /// For the friends feed, from start on: reads Steam's sign-in from Scarlett's browser, then settles beside it
        /// whether the sign-in still holds, which can take a page load or two.
        /// </summary>
        internal async Task ReadSteamSessionAsync()
        {
            await LoadSteamSessionAsync();
            _ = CheckSteamSignInAsync();
        }

        /// <summary>Settles whether the sign-in has expired; Settings → Accounts follows, and a notice says so once.</summary>
        private async Task CheckSteamSignInAsync()
        {
            if (SettingsStore.Data.LinkedSteamId is not string linked) return;
            try
            {
                var before = SteamCommunity.SignIn;
                var state = await SteamCommunity.CheckSignInAsync(linked);
                if (state != before) _settings.Refresh();
                if (ExpiryNotice.Take(state)) _host.ShowToast(L10n.Get("SteamSignInExpiredNotice"));
            }
            catch (Exception ex) { DebugLogger.Log($"[Steam] checking the sign-in failed: {ex.GetType().Name}"); }
        }

        /// <summary>
        /// Reads Steam's sign-in from Scarlett's browser. With renew, first loads steamcommunity.com pages in it, so Steam
        /// renews an expired sign-in (its renewal cookie lives in that browser), and returns /chat/clientjstoken's token.
        /// </summary>
        internal async Task<string?> LoadSteamSessionAsync(bool renew = false)
        {
            string? chatToken = null;
            bool? signedIn = null;
            int signIns = SteamCommunity.SignInCount;
            var web = new WebView2 { Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false };
            _busy++;
            try
            {
                _root.Children.Add(web);
                await web.EnsureCoreWebView2Async();
                if (renew) (chatToken, signedIn) = await RenewSteamSignInAsync(web.CoreWebView2);
                var cookies = await web.CoreWebView2.CookieManager.GetCookiesAsync("https://steamcommunity.com");
                SteamCommunity.UseSession(cookies.Select(c => new System.Net.Cookie(c.Name, c.Value, c.Path, c.Domain) { Secure = c.IsSecure, HttpOnly = c.IsHttpOnly }));
                DebugLogger.Log($"[Friends] Steam session: {cookies.Count} cookies, signed in: {SteamCommunity.HasSession}");
                if (signIns == SteamCommunity.SignInCount && SteamCommunity.NoteSignIn(signedIn)) _settings.Refresh();
                _ = _libraryFeed.RefreshSteamOwnedWithSessionAsync();
                if (!renew) Services.Downloads.SteamRemoteProbe.RunIfAsked();
            }
            catch (Exception ex) { DebugLogger.Log($"[Friends] Steam session unavailable: {ex.GetType().Name} {ex.Message}"); }
            finally
            {
                _busy--;
                // An awaited browser call continues right where the browser reports its result, so the lines above can
                // be running inside one of the browser's own callbacks. Closing it from in there leaves the browser's
                // code to carry on with what was just destroyed, which ended Scarlett now and then (an access violation
                // in WebView2). So it is closed on a later turn of the UI thread, after that callback has returned.
                // If the queue no longer takes work, Scarlett is closing and the browser goes with it.
                _dispatcher.TryEnqueue(() =>
                {
                    _root.Children.Remove(web);
                    web.Close();
                });
            }
            return chatToken;
        }

        /// <summary>For SteamCommunity.RenewSession: renew Steam's sign-in in Scarlett's browser, on the UI thread.</summary>
        internal Task<string?> RenewSteamSessionAsync()
        {
            if (SettingsStore.Data.LinkedSteamId == null) return Task.FromResult<string?>(null);
            var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_dispatcher.TryEnqueue(async () =>
                {
                    try { done.TrySetResult(await LoadSteamSessionAsync(renew: true)); }
                    catch (Exception ex) { done.TrySetException(ex); }
                }))
                done.TrySetResult(null);
            return done.Task;
        }

        /// <summary>
        /// The chat token endpoint first (light); if that isn't signed in, a real page (Steam renews there), then again.
        /// Also whether Steam has the account signed in after that (<see cref="SteamSignInCheck.AfterRenewing"/>).
        /// </summary>
        private static async Task<(string? Token, bool? SignedIn)> RenewSteamSignInAsync(Microsoft.Web.WebView2.Core.CoreWebView2 web)
        {
            const string chat = "https://steamcommunity.com/chat/clientjstoken";
            var first = await SteamChatTokenAsync(web, chat);
            if (first.Token != null) return (first.Token, true);
            bool loaded = await NavigateQuietlyAsync(web, "https://steamcommunity.com/my/");
            var second = await SteamChatTokenAsync(web, chat);
            return (second.Token, SteamSignInCheck.AfterRenewing(first.LoggedIn, loaded, second.LoggedIn));
        }

        private static async Task<(string? Token, bool? LoggedIn)> SteamChatTokenAsync(Microsoft.Web.WebView2.Core.CoreWebView2 web, string url)
        {
            if (!await NavigateQuietlyAsync(web, url)) return (null, null);
            try
            {
                var script = await web.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
                using var doc = JsonDocument.Parse(script);
                var body = doc.RootElement.ValueKind == JsonValueKind.String ? doc.RootElement.GetString() : null;
                var (loggedIn, _, token) = SteamWebToken.ParseClientJsToken(body);
                DebugLogger.Log($"[Steam] chat token page: signed in {loggedIn}, token {SteamWebToken.Describe(token, DateTimeOffset.UtcNow)}");
                return (SteamWebToken.Usable(token, DateTimeOffset.UtcNow) ? token : null, SteamSignInCheck.LoggedIn(body));
            }
            catch (Exception ex) { DebugLogger.Log($"[Steam] chat token page unreadable: {ex.GetType().Name}"); return (null, null); }
        }

        /// <summary>Navigate and wait for it to finish, at most 15 s. Logs the address without its query.</summary>
        private static async Task<bool> NavigateQuietlyAsync(Microsoft.Web.WebView2.Core.CoreWebView2 web, string url)
        {
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Done(Microsoft.Web.WebView2.Core.CoreWebView2 sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e) => finished.TrySetResult(e.IsSuccess);
            web.NavigationCompleted += Done;
            try
            {
                web.Navigate(url);
                bool inTime = await Task.WhenAny(finished.Task, Task.Delay(TimeSpan.FromSeconds(15))) == finished.Task;
                bool ok = inTime && finished.Task.Result;
                DebugLogger.Log($"[Steam] renewing the sign-in: {new Uri(url).GetLeftPart(UriPartial.Path)} {(inTime ? ok ? "loaded" : "failed" : "timed out")}");
                return ok;
            }
            finally { web.NavigationCompleted -= Done; }
        }
    }
}
