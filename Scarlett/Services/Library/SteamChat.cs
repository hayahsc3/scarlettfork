using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Steam messages with friends, over the connection Steam's own web chat uses (<see cref="SteamChatSession"/>), with the
    /// sign-in in SteamCommunity.cs. Experimental and off until the player turns it on (Settings → Accounts → Steam chat, or
    /// beside a Steam friend), after being told that Steam's terms don't allow it: while off nothing is asked of Steam's
    /// chat. Everything goes over that one connection, which stands only while the Friends page shows.
    /// </summary>
    internal sealed class SteamChat : IChatService
    {
        internal const string Base = "https://api.steampowered.com/IFriendMessagesService/";
        /// <summary>The conversations, newest first. Only ChatCheck asks this way.</summary>
        internal const string SessionsQuery = "GetActiveMessageSessions/v1/?lastmessage_since=0&only_sessions_with_messages=true";
        private const int PageSize = 30;

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
        private static readonly ChatAbilities Off = new(Read: false, Send: false, History: false, Unread: false, MaxLength: 0),
            // The longest Steam takes isn't published; its own page stops at 5000 and reports say 2048.
            On = new(Read: true, Send: true, History: true, Unread: true, MaxLength: 2000, Rewrites: true);

        private volatile SteamChatSession? _session;
        private Action<ChatEvent>? _said;

        public FriendService Service => FriendService.Steam;
        public ChatAbilities Can => TurnedOn ? On : Off;
        public string? Me => Account;

        /// <summary>Only on the Experimental channel. On Stable it is as off, and what the player chose is kept.</summary>
        internal static bool Offered => ChatSwitches.Steam && ExperimentalFeatures.IsOn(ExperimentalFeature.SteamChat);

        /// <summary>The player turned it on, for the Steam account linked now.</summary>
        internal static bool TurnedOn => Offered && Account is string linked && SettingsStore.Data.SteamChatAccount == linked;

        /// <summary>The Steam account linked, which it would be turned on for.</summary>
        internal static string? Account =>
#if DEBUG
            DevPreview.FriendsFile != null ? "demo-me" :
#endif
            SettingsStore.Data.LinkedSteamId;
        public bool SignedIn => Me != null;
        public bool HasLive => true;
        public bool NeedsLive => true;

        public bool CanTurnOn => Offered && Account != null && !TurnedOn;

        public async Task LiveAsync(Action<ChatEvent> said, CancellationToken ct)
        {
            if (!Can.Read || Me is not string me) return;
            var session = new SteamChatSession(Http);
            _said = said;
            _session = session;
            try
            {
                await session.RunAsync(async c => await SteamCommunity.ChatLogonAsync(me, c) ?? throw new ChatRefusedException(ChatStop.SignInEnded, "Steam chat: no sign-in to use"),
                    online: !SettingsStore.Data.SteamChatKeepStatus, said, ct);
            }
            finally { if (_session == session) _session = null; }
        }

        public async Task<IReadOnlyList<ChatConversation>?> InboxAsync() =>
            Me is string me && _session is { } session ? await session.InboxAsync(me) : null;

        public async Task<ChatPage?> ConversationAsync(string friendId, string? continuation) =>
            SteamChatData.Account(friendId) != null && _session is { } session ? await session.ConversationAsync(friendId, continuation, PageSize) : null;

        public async Task<ChatSend> SendAsync(string friendId, string text)
        {
            if (!Can.Send || SteamChatData.Account(friendId) == null || text.Length == 0 || _session is not { } session) return ChatSend.Failed;
            var said = _said;
            var (end, message, result) = await session.SendAsync(friendId, text);
            DebugLogger.Log($"[Chat] Steam send: {end}, result {result}");
            // Steam said where it stands in the conversation: that is the message, whatever Steam makes of its words.
            if (message != null) said?.Invoke(new ChatEvent(ChatEventKind.Message, friendId, Message: message));
            return end;
        }
    }
}
