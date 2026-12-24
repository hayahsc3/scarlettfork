using System;

namespace Scarlett.Services.Downloads
{
    /// <summary>Why Legendary didn't start a game.</summary>
    internal enum LegendaryRefusal
    {
        /// <summary>Epic has a newer version: Epic's games don't start until they are updated.</summary>
        OutOfDate,
        /// <summary>It couldn't sign in: signed out, or no connection.</summary>
        SignIn,
        Other,
    }

    /// <summary>
    /// Reads why `legendary launch` ended with an error. It checks for an update before it starts a game and exits with 1
    /// when there is one, without a window or anything else to see: the reason is only in its log lines. No WinUI here.
    /// </summary>
    internal static class LegendaryLaunchCheck
    {
        public const string OutOfDateText = "Game is out of date";
        public const string LoginText = "Login failed";
        /// <summary>Signed out: Legendary ends with an unhandled error rather than a line of its own.</summary>
        public const string SignedOutText = "No saved credentials";

        /// <summary>Null when it started the game; otherwise why it didn't.</summary>
        public static LegendaryRefusal? Read(int code, string? output)
        {
            if (code == 0) return null;
            if (output?.Contains(OutOfDateText, StringComparison.OrdinalIgnoreCase) == true) return LegendaryRefusal.OutOfDate;
            if (output?.Contains(LoginText, StringComparison.OrdinalIgnoreCase) == true
                || output?.Contains(SignedOutText, StringComparison.OrdinalIgnoreCase) == true) return LegendaryRefusal.SignIn;
            return LegendaryRefusal.Other;
        }
    }
}
