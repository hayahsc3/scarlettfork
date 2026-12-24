using System;
using System.Threading.Tasks;
using Windows.Security.Credentials;

namespace Scarlett.Services
{
    /// <summary>
    /// API keys and other secrets, kept in the Windows Credential Locker (encrypted, per user and per app) instead of the
    /// plain-text settings file. Nothing here waits for Windows on the calling thread: right after a restart the Locker can
    /// take over a minute to answer, and Windows closes an app whose UI waits that long. So a value has three states
    /// (<see cref="SecretState"/>): while it isn't known, nobody is signed out and no key is missing. The rules are in
    /// <see cref="SecretCache"/>.
    /// </summary>
    internal static class SecretStore
    {
        public const string SteamGridDb = "SteamGridDB", IsThereAnyDeal = "IsThereAnyDeal";

        /// <summary>How long work in the background waits for an answer before it goes on without one.</summary>
        private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(5), CloseLimit = TimeSpan.FromSeconds(2);

        private static readonly SecretCache Cache = new(new CredentialLocker(), line => DebugLogger.Log("[Secrets] " + line));

        static SecretStore() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();

        /// <summary>
        /// A value somebody was told isn't known yet is known now (its name), or one Windows refused to store is back to what
        /// it was. Raised on a worker thread.
        /// </summary>
        public static event Action<string>? Answered
        {
            add => Cache.Answered += value;
            remove => Cache.Answered -= value;
        }

        /// <summary>As Scarlett starts: asked for in the background, so it is usually known by the time a page needs it.</summary>
        public static void Preload(params string[] names)
        {
            foreach (string name in names) Cache.Preload(name);
        }

        /// <summary>The value, or null for none and also while it isn't known: ask <see cref="Unreadable"/> before taking null for "none".</summary>
        public static string? Get(string name) => Cache.Ask(name).Value;

        public static SecretState State(string name) => Cache.Ask(name).State;

        /// <summary>Windows hasn't said whether there is one: it wasn't read yet, or couldn't be.</summary>
        public static bool Unreadable(string name) => Cache.Ask(name).State == SecretState.NotKnown;

        /// <summary>For work in the background: waits a few seconds for Windows' answer.</summary>
        public static Task<Secret> ReadAsync(string name) => Cache.AskAsync(name, ReadLimit);

        /// <summary>Waits for Windows' answer however long it takes; not known only when Windows couldn't read it.</summary>
        public static Task<Secret> AnswerAsync(string name) => Cache.AskAsync(name, null);

        /// <summary>Before a restart that skips the usual clean-up: what was written reaches Windows first, for up to 2 s.</summary>
        public static void Flush() => Cache.Flush(CloseLimit);

        /// <summary>
        /// Stores the value, or removes it when empty. It counts here at once; the task ends once Windows has it, false when
        /// Windows refused it (the value before then counts again). Never throws. Don't wait for it on the UI thread.
        /// </summary>
        public static Task<bool> SetAsync(string name, string? value) => Cache.WriteAsync(name, value);

        /// <summary>Stores the value unless Windows already keeps one; true once it keeps one.</summary>
        public static Task<bool> SetIfNoneAsync(string name, string value) => Cache.WriteIfNoneAsync(name, value);

        private sealed class CredentialLocker : ISecretVault
        {
            private const string Resource = "Scarlett";
            private const int NotFound = unchecked((int)0x80070490);

            public string? Read(string name)
            {
                try
                {
                    var credential = new PasswordVault().Retrieve(Resource, name);
                    credential.RetrievePassword();
                    return credential.Password;
                }
                catch (Exception ex) when (ex.HResult == NotFound) { return null; }
            }

            public void Write(string name, string? value)
            {
                var vault = new PasswordVault();
                // Adding replaces the value stored under this name, so the old one stays when the new one is refused.
                if (value != null) { vault.Add(new PasswordCredential(Resource, name, value)); return; }
                try { vault.Remove(vault.Retrieve(Resource, name)); }
                catch (Exception ex) when (ex.HResult == NotFound) { /* nothing stored */ }
            }
        }
    }
}
