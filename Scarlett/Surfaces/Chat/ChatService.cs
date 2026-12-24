using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>What Scarlett can do with a service's messages, so the page offers only that.</summary>
    /// <param name="Read">Conversations can be read here. Otherwise nothing is asked of the service.</param>
    /// <param name="Send">Messages can be sent from Scarlett. Off with <paramref name="Read"/> while its chat is off.</param>
    /// <param name="History">Messages from before Scarlett started can be read.</param>
    /// <param name="Unread">The service says what is unread.</param>
    /// <param name="MaxLength">The longest message it takes.</param>
    /// <param name="Rewrites">It may list a message sent in words of its own (<see cref="ChatText.CouldBe"/>).</param>
    internal sealed record ChatAbilities(bool Read, bool Send, bool History, bool Unread, int MaxLength, bool Rewrites = false);

    /// <summary>How a send ended, as far as the service said.</summary>
    internal enum ChatSend
    {
        /// <summary>Not taken: the player decides whether to try again. Never retried by itself.</summary>
        Failed,
        /// <summary>Not taken, and it won't be: the service doesn't let the player write to this friend (their privacy settings, or no longer friends).</summary>
        NotAllowed,
        /// <summary>Not taken: too many messages in a short time.</summary>
        TooFast,
        /// <summary>The service took the message. It counts as delivered once the conversation lists it.</summary>
        Accepted,
        /// <summary>It went out and no clear answer came back (the connection dropped): it may have arrived, so only the conversation says.</summary>
        Unanswered,
    }

    /// <summary>
    /// One service's messages with friends: Xbox (XboxChat), Steam (SteamChat), Epic (EpicChat). One conversation per
    /// friend and service: the same person on two services isn't merged. Message text is never logged or written to disk,
    /// nothing is marked read on the service, and a message is only ever sent on the player's press.
    /// </summary>
    internal interface IChatService
    {
        FriendService Service { get; }
        ChatAbilities Can { get; }

        /// <summary>The player is signed in, as far as is known without asking the service.</summary>
        bool SignedIn { get; }

        /// <summary>Whether the player is signed in isn't known yet: not the same as signed out.</summary>
        bool SignInUnreadable => false;

        /// <summary>The player's own id on the service; null while signed out.</summary>
        string? Me { get; }

        /// <summary>Its chat is off, and the player can turn it on beside the friend after reading what that means.</summary>
        bool CanTurnOn => false;

        /// <summary>Messages can be had as they arrive (<see cref="LiveAsync"/>).</summary>
        bool HasLive => false;

        /// <summary>Everything goes over the live connection: without it nothing can be read or sent.</summary>
        bool NeedsLive => false;

        /// <summary>
        /// Stays connected and says what happens, on any thread, until cancelled or the connection ends. Only ever called
        /// while the Friends page shows (<see cref="ChatLiveRule"/>). Throws when it can't connect, and
        /// <see cref="ChatRefusedException"/> when the service refuses.
        /// </summary>
        Task LiveAsync(Action<ChatEvent> said, CancellationToken ct) => Task.CompletedTask;

        /// <summary>
        /// The newest conversations. Null while signed out. Throws when the service can't be reached, and
        /// <see cref="ChatRefusedException"/> when it refuses: it isn't asked again then until the player wants it.
        /// </summary>
        Task<IReadOnlyList<ChatConversation>?> InboxAsync();

        /// <summary>A page of a conversation: the newest (null) or the one before a continuation. Null while signed out. Throws as above.</summary>
        Task<ChatPage?> ConversationAsync(string friendId, string? continuation);

        /// <summary>Sends a text message, once. Never throws.</summary>
        Task<ChatSend> SendAsync(string friendId, string text);

        /// <summary>The id the service gave the last message sent to this friend from here; null when it gave none.</summary>
        string? LastSentId(string friendId) => null;
    }
}
