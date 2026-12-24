using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>What came of asking one service for the player's friends.</summary>
    internal enum FriendServiceState
    {
        /// <summary>Not signed in to here.</summary>
        SignedOut,
        /// <summary>Windows hasn't said yet whether there is a sign-in here. Nothing is said about it, and no sign-in offered.</summary>
        NotKnown,
        /// <summary>The service ended the sign-in, not the player: only they can start it again. Known for Xbox only.</summary>
        SignInLost,
        /// <summary>Signed in, but the list couldn't be read, and there is none from the last minutes to show instead.</summary>
        Failed,
        /// <summary>Not read this time; the list from a few minutes ago is still shown.</summary>
        Kept,
        /// <summary>It answered without a list: Steam does for a private profile.</summary>
        NoList,
        /// <summary>Read, and nobody is on it.</summary>
        Empty,
        Listed,
    }

    /// <summary>
    /// What the Friends page says about the services themselves, so that friends don't go missing without a word: signed
    /// out, a sign-in that ended, a list that couldn't be read and an empty list all read differently. XAML-free, so the
    /// tests can hold it.
    /// </summary>
    internal static class FriendsStatus
    {
        /// <param name="failed">It couldn't be asked or read, with the player signed in.</param>
        /// <param name="known">Whether there is a sign-in is known at all.</param>
        /// <param name="count">The friends it listed, or null without a list.</param>
        /// <param name="keptFresh">Friends from its last answer are shown, and that was minutes ago.</param>
        public static FriendServiceState Of(bool signedIn, bool lost, bool failed, int? count, bool keptFresh, bool known = true) =>
            count is int n ? n > 0 ? FriendServiceState.Listed : FriendServiceState.Empty
            : failed ? keptFresh ? FriendServiceState.Kept : FriendServiceState.Failed
            : !known ? FriendServiceState.NotKnown
            : signedIn ? FriendServiceState.NoList
            : lost ? FriendServiceState.SignInLost : FriendServiceState.SignedOut;

        /// <summary>
        /// What the line over the list is about, or null when there is nothing to say: a sign-in to renew first, as only the
        /// player can do something about it, or else the lists that couldn't be read.
        /// </summary>
        public static (FriendServiceState State, IReadOnlyList<FriendService> Services)? Notice(IReadOnlyDictionary<FriendService, FriendServiceState> states)
        {
            foreach (var state in new[] { FriendServiceState.SignInLost, FriendServiceState.Failed })
                if (With(states, state) is { Count: > 0 } services) return (state, services);
            return null;
        }

        public static IReadOnlyList<FriendService> With(IReadOnlyDictionary<FriendService, FriendServiceState> states, FriendServiceState state) =>
            states.Where(s => s.Value == state).Select(s => s.Key).OrderBy(s => s).ToList();
    }
}
