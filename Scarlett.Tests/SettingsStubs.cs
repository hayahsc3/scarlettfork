using System.Collections.Generic;

// What the settings classes name in the app and can't bring along (resources, the Credential Locker, the settings file on
// disk). The tests of what is saved never go through these.
namespace Scarlett.Services
{
    internal static class L10n
    {
        internal static string Get(string key) => key;
        internal static string Format(string key, params object?[] values) => key + ": " + string.Join(", ", values);
    }

    internal static class SecretStore
    {
        private static readonly Dictionary<string, string?> Kept = new();
        public static string? Get(string name) { lock (Kept) return Kept.GetValueOrDefault(name); }
        public static bool Set(string name, string? value) { lock (Kept) Kept[name] = value; return true; }
    }

    internal static class SettingsStore
    {
        public static Models.ScarlettSettingsData Data { get; } = new();
    }
}
