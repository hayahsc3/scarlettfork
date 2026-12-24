using System;
using System.Text.Json;

namespace Scarlett.Services.Downloads
{
    /// <summary>What Legendary's <c>status --json</c> says about the Epic sign-in.</summary>
    internal static class LegendarySignIn
    {
        /// <summary>
        /// Whether Epic is signed in; null when that couldn't be found out. Legendary checks the sign-in with Epic first and
        /// fails without a connection, which isn't "signed out": it deletes its saved sign-in (user.json) when Epic turns
        /// that down or the player signs out, so while the file is there the answer is still open.
        /// </summary>
        /// <param name="saved">Legendary has a saved sign-in, looked at after it ran.</param>
        public static bool? Read(int exitCode, string output, bool saved)
        {
            if (exitCode == 0)
                try
                {
                    using var doc = JsonDocument.Parse(output);
                    var account = doc.RootElement.GetProperty("account").GetString();
                    return !string.IsNullOrEmpty(account) && !account.Contains("not logged in", StringComparison.OrdinalIgnoreCase);
                }
                catch { }
            return saved ? null : false;
        }
    }
}
