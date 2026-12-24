using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services.Downloads;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Epic messages with friends (<see cref="EpicChatSession"/>), with the sign-in Legendary keeps. Experimental and off
    /// until the player turns it on (beside a friend, or Settings → Accounts → Epic chat), after being told that Epic hasn't approved it and
    /// that the first message sent adds a signing key to their account. The key's private half is kept in Windows'
    /// Credential Locker (<see cref="SecretStore"/>) and deleted when chat is turned off. Epic has no way to take a key
    /// back; without its private half it is of no use to anyone, and it runs out after 60 days.
    /// </summary>
    internal sealed class EpicChat : IChatService
    {
        // No redirects: the sign-in and what is written go to Epic's own address or nowhere.
        private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
        private static readonly ChatAbilities Off = new(Read: false, Send: false, History: false, Unread: false, MaxLength: 0),
            // The longest Epic takes isn't published; others stop at 2048.
            On = new(Read: true, Send: true, History: true, Unread: true, MaxLength: 500);
        private static readonly EpicChatKeys Keys = new(SecretStore.ReadAsync, SecretStore.SetAsync, what => DebugLogger.Log("[Chat] Epic: " + what));

        private readonly EpicChatSession.RefusedToken _refused = new();
        private volatile EpicChatSession? _session;

        public FriendService Service => FriendService.Epic;
        public ChatAbilities Can => TurnedOn ? On : Off;
        public string? Me => TurnedOn ? SettingsStore.Data.EpicChatAccount : null;
        public bool SignedIn => TurnedOn;
        public bool HasLive => true;
        public bool NeedsLive => true;

        /// <summary>Offered beside every Epic friend: they are only listed while signed in, and turning it on looks at the account again.</summary>
        public bool CanTurnOn => Offered && !TurnedOn;

        /// <summary>Only on the Experimental channel. On Stable it is as off, and what the player chose is kept, without a key.</summary>
        internal static bool Offered => ChatSwitches.Epic && ExperimentalFeatures.IsOn(ExperimentalFeature.EpicChat);

        internal static bool TurnedOn => Offered && SettingsStore.Data.EpicChatAccount != null;

        /// <summary>The Epic account signed in now, from Legendary's own file; null for none.</summary>
        internal static string? Account
        {
            get
            {
#if DEBUG
                if (DevPreview.FriendsFile != null) return "demo-me";
#endif
                try
                {
                    var file = Path.Combine(Legendary.ConfigDir, "user.json");
                    if (!File.Exists(file)) return null;
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("account_id", out var a) && a.ValueKind == JsonValueKind.String
                        && EpicChatData.IsAccount(a.GetString()) ? a.GetString() : null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
            }
        }

        /// <summary>
        /// Turned on for the account signed in now, or off, which deletes the signing key's private half from this device.
        /// It counts at once, and the caller saves the setting then. The task ends when Windows has deleted the key, false
        /// when it didn't (chat is off all the same).
        /// </summary>
        internal static Task<bool> TurnAsync(bool on)
        {
            SettingsStore.Data.EpicChatAccount = on ? Account : null;
            if (TurnedOn) SettingsStore.Data.EpicChatKeyLeft = false;
            return on ? Task.FromResult(true) : ForgetKeyAsync();
        }

        private static async Task<bool> ForgetKeyAsync()
        {
            // Noted until it is gone: Scarlett may close first, or Windows refuse.
            SettingsStore.Data.EpicChatKeyLeft = true;
            var forgetting = Keys.ForgetAsync();
            int before = Keys.Forgotten;
            bool gone = await forgetting;
            if (gone && before == Keys.Forgotten) // turned off again since: that one says when it is gone
            {
                SettingsStore.Data.EpicChatKeyLeft = false;
                SettingsStore.Save();
            }
            DebugLogger.Log(gone ? "[Chat] Epic: no signing key on this device any more" : "[Chat] Epic: the signing key couldn't be deleted from this device");
            return gone;
        }

        /// <summary>Legendary's sign-in, renewed when it must be. Not to be had while there is one (no network yet): that is no sign-in ended.</summary>
        private static async Task<(string Token, string Account)?> SignInAsync()
        {
            (string, string)? session;
            // Renewing runs another program, which could hang, and a message being sent waits for it.
            try { session = await EpicFriends.SessionAsync().WaitAsync(TimeSpan.FromSeconds(60)); }
            catch (TimeoutException) { throw new IOException("Epic: renewing the sign-in took too long"); }
            if (session == null && Account != null) throw new IOException("Epic: the sign-in couldn't be renewed");
            return session;
        }

        /// <summary>Asked before every request, so nothing under way asks Epic for more once chat is off, also if that was during the renewal.</summary>
        private async Task<(string Token, string Account)?> SignInWhileOnAsync(string me)
        {
            var session = Me == me ? await SignInAsync() : null;
            return Me == me ? session : throw new OperationCanceledException("Epic chat is off");
        }

        /// <summary>
        /// As Scarlett starts and when the update channel changes: a key that turning chat off didn't delete goes now, and so
        /// does any on the Stable channel, where nothing in Settings could delete it. The player's choice stays.
        /// </summary>
        internal static async Task TidyAsync()
        {
            if (TurnedOn || (SettingsStore.Data.EpicChatAccount == null && !SettingsStore.Data.EpicChatKeyLeft)) return;
            await ForgetKeyAsync();
        }

        public async Task LiveAsync(Action<ChatEvent> said, CancellationToken ct)
        {
            if (Me is not string me) return;
            if (await SignInAsync() is var (_, account) && account != me && !ct.IsCancellationRequested)
            {
                // Another account signed in since: it wasn't asked, and the key isn't its own.
                DebugLogger.Log("[Chat] Epic: another account is signed in, so its chat is off until turned on for that one");
                _ = TurnAsync(on: false);
                SettingsStore.Save();
                HostEvents.SettingChanged(nameof(ScarlettSettingsData.EpicChatAccount));
                return;
            }
            // Renewing the sign-in can take a while: a connection given up meanwhile mustn't take the place of the one after it.
            ct.ThrowIfCancellationRequested();
            var session = new EpicChatSession(Http, me, () => SignInWhileOnAsync(me), refused: _refused);
            _session = session;
            try { await session.RunAsync(said, ct); }
            finally { if (_session == session) _session = null; }
        }

        public async Task<IReadOnlyList<ChatConversation>?> InboxAsync() => _session is { } session ? await session.InboxAsync() : null;

        public async Task<ChatPage?> ConversationAsync(string friendId, string? continuation)
        {
            if (!EpicChatData.IsAccount(friendId) || _session is not { } session) return null;
            var (page, dropped) = await session.ConversationAsync(friendId, continuation);
            if (dropped > 0) DebugLogger.Log($"[Chat] Epic: {dropped} message{(dropped == 1 ? "" : "s")} not shown, not signed by their sender");
            return page;
        }

        public async Task<ChatSend> SendAsync(string friendId, string text)
        {
            if (!Can.Send || !EpicChatData.IsAccount(friendId) || text.Length == 0 || _session is not { } session || Me is not string me) return ChatSend.Failed;
            int before = Keys.Forgotten;
            bool Still() => Me == me && Keys.Forgotten == before;
            var (end, detail) = await session.SendAsync(friendId, text, () => Keys.ForAsync(me, seed => session.RegisterAsync(seed, Still), () => DateTimeOffset.UtcNow, before), Still);
            DebugLogger.Log($"[Chat] Epic send: {end}, {detail}");
            return end;
        }
    }
}
