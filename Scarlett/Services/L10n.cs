using Microsoft.Windows.ApplicationModel.Resources;
using Scarlett.Models;
using System;
using System.Collections.Concurrent;
using System.Globalization;

namespace Scarlett.Services
{
    internal static class L10n
    {
        private static readonly Lazy<ResourceLoader> Loader = new(() => new ResourceLoader());

        /// <summary>
        /// The texts already asked for, by key: a menu reads the same few on every press, and each read of the package's
        /// resources costs a call into Windows. No larger than the resource file (a key it doesn't have isn't kept), and
        /// dropped when the language is set (<see cref="Forget"/>).
        /// </summary>
        private static readonly ConcurrentDictionary<string, string> Texts = new();

        /// <summary>The text, with the buttons it names written as the prompts draw them now (<see cref="PadFace.InWords"/>).</summary>
        internal static string Get(string key) => PadFace.InWords(Marked(key));

        /// <summary>
        /// The text with the buttons it names still marked ("press [Y] to show it"), for a line that is written again when the
        /// prompts change (ButtonGlyph.Say).
        /// </summary>
        internal static string Marked(string key)
        {
            if (Texts.TryGetValue(key, out var kept)) return kept;
            string text = Loader.Value.GetString(key);
            if (!string.IsNullOrEmpty(text)) Texts[key] = text;
            return text;
        }

        /// <summary>The language was set (<see cref="AppLanguage.Set"/>): every text is asked for again, as before any was kept.</summary>
        internal static void Forget() => Texts.Clear();

        internal static string Format(string key, params object?[] values) =>
            string.Format(CultureInfo.CurrentCulture, Get(key), values);

        /// <summary><see cref="Format"/> with the buttons still marked, as <see cref="Marked"/>.</summary>
        internal static string FormatMarked(string key, params object?[] values) =>
            string.Format(CultureInfo.CurrentCulture, Marked(key), values);

        /// <summary>A game's store name for people. Steam and Xbox read the same everywhere; "Added by you" and "Emulated" do not.
        /// Lives here rather than on <see cref="Game"/> because the tests compile that model without WinUI.</summary>
        internal static string SourceLabel(Game game) =>
            game.Source switch
            {
                GameSource.Manual => Get(game.IsApp ? "App" : "AddedByYou"),
                GameSource.Emulated => Get("Emulated"),
                _ => game.SourceLabel,
            };
    }
}
