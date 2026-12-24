using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Services
{
    /// <summary>Scarlett's own settings, kept in LocalState\scarlett-settings.json.</summary>
    public static class SettingsStore
    {
        private static readonly string PathOnDisk = Path.Combine(ApplicationData.Current.LocalFolder.Path, "scarlett-settings.json");
        private static ScarlettSettingsData? _data;

        public static event Action? Changed;

        public static ScarlettSettingsData Data
        {
            get
            {
                if (_data != null) return _data;
                _data = SafeFile.Read(PathOnDisk, text => JsonSerializer.Deserialize(text, ScarlettJsonContext.Default.ScarlettSettingsData));
                bool hasSettings = _data != null;
                _data ??= new ScarlettSettingsData();
                SettingsUpgrade.Run(_data, hasSettings, AllyModel.Current, () => LegionModel.Current != null,
                    () => Extensions.ActiveTheme.Store.SelectedId, (_, note) =>
                    {
                        Write(_data);
                        if (note != null) DebugLogger.Log(note);
                    });
                return _data;
            }
        }

        // The UI thread's queue (MainWindow, at start). Until then everything runs on the UI thread.
        private static Microsoft.UI.Dispatching.DispatcherQueue? _ui;

        /// <summary>
        /// From MainWindow as it starts: <see cref="Changed"/> is raised on this queue's thread from then on, whichever
        /// thread saved. Its listeners are menus and pages among others, which may only be touched there, and some saves
        /// come from workers (a game preset's switch, a power plan switch, the Command Center widget's commands).
        /// </summary>
        public static void UseDispatcher(Microsoft.UI.Dispatching.DispatcherQueue ui)
        {
            _ui = ui;
            _ = MoveKeysToCredentialLockerAsync(Data, ui);
        }

        public static void Save()
        {
            Write(Data);
            var ui = _ui;
            if (ui == null || ui.HasThreadAccess) Changed?.Invoke();
            // Off the UI thread: the listeners hear of it on their own thread. Nothing when the queue is gone (Scarlett is
            // closing).
            else ui.TryEnqueue(() => Changed?.Invoke());
        }

        // One save at a time: game presets save from their own worker while the UI thread may save too, and the newer
        // settings must be the ones handed over last. The file itself is written off this thread (SafeFile).
        private static readonly object WriteGate = new();

        private static void Write(ScarlettSettingsData data)
        {
            lock (WriteGate)
            {
                try { SafeFile.Write(PathOnDisk, JsonSerializer.Serialize(data, ScarlettJsonContext.Default.ScarlettSettingsData)); }
                catch (Exception ex) { DebugLogger.Log($"[Settings] save failed: {ex.Message}"); }
            }
        }

        /// <summary>
        /// Older versions saved API keys in the settings file; move them to the Credential Locker once. Windows may take its
        /// time to answer, so this runs beside the start; the keys in the file count meanwhile.
        /// </summary>
        private static async Task MoveKeysToCredentialLockerAsync(ScarlettSettingsData d, Microsoft.UI.Dispatching.DispatcherQueue ui)
        {
            string? art = d.LegacySteamGridDbApiKey, prices = d.LegacyIsThereAnyDealKey;
            if (art == null && prices == null) return;
            // A key leaves the file only once the Credential Locker holds it, so a failure never loses it; and one that is
            // there already is newer, so it is never replaced, also when Windows can't say whether there is one.
            bool artMoved = await MovedAsync(art, SecretStore.SteamGridDb).ConfigureAwait(false);
            bool pricesMoved = await MovedAsync(prices, SecretStore.IsThereAnyDeal).ConfigureAwait(false);
            if (!(art != null && artMoved) && !(prices != null && pricesMoved)) return;
            // The settings are changed on the UI thread, as everywhere else.
            ui.TryEnqueue(() =>
            {
                if (artMoved) d.LegacySteamGridDbApiKey = null;
                if (pricesMoved) d.LegacyIsThereAnyDealKey = null;
                // The version before holds the keys as plain text: it isn't kept as the backup.
                lock (WriteGate)
                {
                    try { SafeFile.WriteWithBackup(PathOnDisk, JsonSerializer.Serialize(d, ScarlettJsonContext.Default.ScarlettSettingsData)); }
                    catch (Exception ex) { DebugLogger.Log($"[Settings] save failed: {ex.Message}"); }
                }
                DebugLogger.Log("[Settings] moved API keys to the Credential Locker");
            });

            static async Task<bool> MovedAsync(string? legacy, string name) =>
                Clean(legacy) is not { } key || await SecretStore.SetIfNoneAsync(name, key).ConfigureAwait(false);
        }

        public static string? Clean(string? key) => string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }
}
