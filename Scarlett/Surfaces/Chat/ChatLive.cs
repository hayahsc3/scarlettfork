using System;

namespace Scarlett.Surfaces
{
    /// <summary>What a live connection to a service's messages says.</summary>
    internal enum ChatEventKind
    {
        /// <summary>It stands: from here on messages arrive by themselves.</summary>
        Connected,
        /// <summary>A message, from the friend or the player's own from another device.</summary>
        Message,
        /// <summary>A message was taken back.</summary>
        Deleted,
        /// <summary>The friend is typing.</summary>
        Typing,
        /// <summary>Something else changed (read on another device): the inbox is worth reading again.</summary>
        InboxChanged,
    }

    /// <param name="FriendId">The friend whose conversation it is about; null when only the conversation's own id is known.</param>
    /// <param name="ConversationId">The conversation as the inbox names it (<see cref="ChatConversation.Id"/>), for when the friend isn't known.</param>
    /// <param name="Message">The message that came.</param>
    /// <param name="MessageId">The message taken back.</param>
    internal sealed record ChatEvent(ChatEventKind Kind, string? FriendId = null, string? ConversationId = null, ChatMessage? Message = null, string? MessageId = null);

    /// <summary>Why nothing more is asked of a service until the player presses Try again.</summary>
    internal enum ChatStop
    {
        None,
        /// <summary>It said no: to the sign-in, the request, or the account.</summary>
        Refused,
        /// <summary>It said too much was asked.</summary>
        TooMuch,
        /// <summary>The sign-in is no longer taken.</summary>
        SignInEnded,
        /// <summary>Another connection of the player's took this one's place: never fought over.</summary>
        Elsewhere,
        /// <summary>It couldn't be connected to, several times.</summary>
        NoAnswer,
        /// <summary>The account's own settings on the service don't let it chat, which Scarlett doesn't work around.</summary>
        TurnedOff,
        /// <summary>Scarlett's own limit: connected as often as it will within an hour (<see cref="ChatLiveRule.MostAnHour"/>).</summary>
        Often,
    }

    /// <summary>
    /// The service refused. Nothing more is asked of it (<see cref="ChatFeed"/>), whatever it was that it refused, until the
    /// player presses Try again. The message goes in the log, so it never holds a text, a name, an id or a token.
    /// </summary>
    internal sealed class ChatRefusedException : Exception
    {
        public ChatRefusedException(ChatStop why, string detail, bool liveOnly = false) : base(detail)
        {
            Why = why;
            LiveOnly = liveOnly;
        }

        public ChatStop Why { get; }

        /// <summary>Only the live connection isn't given: messages can still be read by asking, so that goes on.</summary>
        public bool LiveOnly { get; }
    }

    /// <summary>
    /// One switch per service, to ship a release without a service's chat when that service has changed or objects: false
    /// takes it out whatever the player's setting, and nothing is asked of it.
    /// </summary>
    internal static class ChatSwitches
    {
        public static readonly bool Xbox = true, Steam = true, Epic = true;
    }

    /// <summary>
    /// When there is a live connection, and how often the inbox is read beside it. Connected only while the Friends page
    /// shows with Scarlett in front and awake: never behind a game, and not on Scarlett's other pages. XAML-free.
    /// </summary>
    internal static class ChatLiveRule
    {
        /// <summary>With the conversation open and nothing arriving by itself.</summary>
        public static readonly TimeSpan OpenEvery = TimeSpan.FromSeconds(15);

        /// <summary>With a live connection: only in case it lost something.</summary>
        public static readonly TimeSpan LiveEvery = TimeSpan.FromMinutes(5);

        /// <summary>A connection that held this long was a good one: what ended it isn't counted with the failures before.</summary>
        public static readonly TimeSpan Held = TimeSpan.FromMinutes(1);

        /// <summary>The page has to show this long first: passing through it on the way to another tab connects to nothing.</summary>
        public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

        /// <summary>From one connection's start to the next's, however often the page is left and opened again.</summary>
        public static readonly TimeSpan Gap = TimeSpan.FromSeconds(5);

        /// <summary>A visit this long after the last connection ended starts afresh; sooner, its failures still count.</summary>
        public static readonly TimeSpan Forgiven = TimeSpan.FromMinutes(1);

        /// <summary>After "too much was asked", the live connection is left alone this long.</summary>
        public static readonly TimeSpan TooMuchRest = TimeSpan.FromMinutes(15);

        /// <summary>After this many failures in a row it isn't tried again by itself.</summary>
        public const int MostFailures = 4;

        /// <summary>However it comes about (the page opened over and over, a service that drops it every minute), no more connections than this in an hour.</summary>
        public const int MostAnHour = 30;

        /// <summary>How long until another is within <see cref="MostAnHour"/>; those over an hour old are taken out of <paramref name="began"/>.</summary>
        public static TimeSpan HourlyWait(DateTimeOffset now, System.Collections.Generic.Queue<DateTimeOffset> began)
        {
            while (began.Count > 0 && now - began.Peek() >= TimeSpan.FromHours(1)) began.Dequeue();
            return began.Count < MostAnHour ? TimeSpan.Zero : began.Peek() + TimeSpan.FromHours(1) - now;
        }

        public static bool Wanted(bool inFront, bool friendsShowing, bool asleep, bool signedIn, ChatStop stop, bool notGiven) =>
            inFront && friendsShowing && !asleep && signedIn && stop == ChatStop.None && !notGiven;

        public static TimeSpan InboxEvery(bool live, bool conversationOpen) =>
            live ? LiveEvery : conversationOpen ? OpenEvery : MessagePopupRule.InFrontEvery;

        /// <summary>How long still to wait before connecting; zero: now.</summary>
        /// <param name="shown">Since when the page shows.</param>
        /// <param name="began">When the last connection was started, and <paramref name="ended"/> when it ended.</param>
        public static TimeSpan Wait(DateTimeOffset now, DateTimeOffset shown, DateTimeOffset began, DateTimeOffset ended, int failures)
        {
            var from = shown + Settle;
            if (began + Gap > from) from = began + Gap;
            if (ended + Rest(failures) > from) from = ended + Rest(failures);
            return from > now ? from - now : TimeSpan.Zero;
        }

        /// <summary>How long to leave it after this many failures in a row: at once after a good connection dropped, then 15 s, 1 min, 4 min.</summary>
        public static TimeSpan Rest(int failures) =>
            failures <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(300, 15 * Math.Pow(4, failures - 1)));
    }
}
