using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The texts in every language. A text with a broken or missing {0} throws when it is shown, in that language only, so
    /// nobody who tries Scarlett in English sees it.
    /// </summary>
    public class StringResourcesTests
    {
        private const string English = "en-US";

        private static string StringsFolder => Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett", "Strings");

        private static IEnumerable<string> Languages => Directory.GetDirectories(StringsFolder).Select(f => Path.GetFileName(f)!).OrderBy(l => l, StringComparer.Ordinal);

        private static List<(string Name, string Value)> Texts(string language) =>
            XDocument.Load(Path.Combine(StringsFolder, language, "Resources.resw"), LoadOptions.PreserveWhitespace).Root!.Elements("data")
                .Select(data => ((string?)data.Attribute("name") ?? "", (string?)data.Element("value") ?? "")).ToList();

        private static Dictionary<string, string> EnglishTexts() => Texts(English).GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);

        /// <summary>
        /// Two branches can each add the same string name, and git merges them without a conflict; the resource compiler then
        /// fails the build on the duplicate. This catches it in the tests first.
        /// </summary>
        [Fact]
        public void No_language_has_a_string_name_twice()
        {
            var problems = Languages.SelectMany(language => Texts(language)
                .GroupBy(text => text.Name, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => $"{language}: {group.Key}"))
                .ToList();
            Assert.Empty(problems);
        }

        [Fact]
        public void No_language_has_an_empty_text_or_one_English_does_not_have()
        {
            var english = EnglishTexts();
            Assert.True(english.Count > 2000, $"Only {english.Count} English texts were read.");
            var problems = Languages.SelectMany(language => Texts(language).SelectMany(text => new[]
            {
                text.Name.Length == 0 ? $"{language}: a text without a name: \"{text.Value}\"" : null,
                string.IsNullOrWhiteSpace(text.Value) ? $"{language}: {text.Name} is empty, so nothing shows where it belongs" : null,
                english.ContainsKey(text.Name) ? null : $"{language}: {text.Name} isn't an English text (renamed or removed?), so it never shows",
            })).Where(problem => problem != null).ToList();
            Assert.True(problems.Count == 0, string.Join("\n", problems));
        }

        /// <summary>Languages every English text is in. One somebody has started can join when it is complete.</summary>
        private static readonly string[] Complete = { "ar", "es-ES", "id-ID", "it-IT", "pt-BR", "zh-CN" };

        /// <summary>A text missing in a language shows in English there, in the middle of a translated page, and nothing else says so.</summary>
        [Fact]
        public void No_text_is_missing_in_a_language_that_was_complete()
        {
            var english = EnglishTexts();
            var problems = Complete.Select(language => (language, missing: english.Keys.Except(Texts(language).Select(t => t.Name), StringComparer.Ordinal).ToList()))
                .Where(l => l.missing.Count > 0)
                .Select(l => $"{l.language}: {l.missing.Count} missing: {string.Join(", ", l.missing.Take(20))}{(l.missing.Count > 20 ? ", …" : "")}").ToList();
            Assert.True(problems.Count == 0, "These texts show in English in another language. Translate them in Scarlett/Strings/<language>/Resources.resw:\n" + string.Join("\n", problems));
        }

        [Fact]
        public void No_text_has_markup_or_starts_or_ends_with_a_line_end()
        {
            var problems = Languages.SelectMany(language => Texts(language)
                .Where(t => Regex.IsMatch(t.Value, @"^[ \t]*[\r\n]|[\r\n][ \t]*$|</"))
                .Select(t => $"{language}: {t.Name}: \"{t.Value}\"")).ToList();
            Assert.True(problems.Count == 0, "A line end or a tag got into these texts, and players see it:\n" + string.Join("\n", problems));
        }

        private static readonly Regex Placeholder = new(@"\{(\d+)[^{}]*\}", RegexOptions.CultureInvariant);

        private static int ValuesNeeded(string text) => Placeholder.Matches(text).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + 1).DefaultIfEmpty(0).Max();

        /// <summary>Every text that takes values is filled in as L10n.Format does it, in its own language's culture, and shows every value English does.</summary>
        [Fact]
        public void Every_text_with_values_can_be_filled_in_in_every_language()
        {
            var english = EnglishTexts();
            var problems = new List<string>();
            foreach (string language in Languages)
            {
                var culture = CultureInfo.GetCultureInfo(language);
                foreach (var (name, value) in Texts(language))
                {
                    if (!english.TryGetValue(name, out var original)) continue;
                    int needed = ValuesNeeded(original);
                    if (needed == 0)
                    {
                        if (ValuesNeeded(value) > 0) problems.Add($"{language}: {name} has a {{0}} that English doesn't, so it shows as it is: {value}");
                        continue;
                    }
                    try { _ = string.Format(culture, value, Enumerable.Range(1, needed).Cast<object>().ToArray()); }
                    catch (FormatException e) { problems.Add($"{language}: {name} can't be filled in and throws when it is shown ({e.Message}): {value}"); continue; }
                    if (!SameValues(value, original)) problems.Add($"{language}: {name} doesn't show the same values as English: \"{value}\", English \"{original}\"");
                }
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems));
        }

        /// <summary>Whether two texts show the same values, in any order. A language may need to say one of them twice.</summary>
        private static bool SameValues(string a, string b)
        {
            return Used(a).SetEquals(Used(b));

            static HashSet<string> Used(string text) => Placeholder.Matches(text).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        }

        [Theory]
        [InlineData("{1} de {0}", true)]
        [InlineData("{0}: {1} ({0})", true)]
        [InlineData("{0}", false)]
        [InlineData("{0} {1} {2}", false)]
        public void ATranslationMayRepeatOrMoveAValueButNotLoseOne(string translation, bool same) => Assert.Equal(same, SameValues(translation, "{0} of {1}"));

        [Theory]
        [InlineData("\"X\", a, b)", 3)]
        [InlineData("\"X\", list.OfType<Game, Store>().Count())", 2)]
        [InlineData("\"X\", new Dictionary<string, List<int>>(a, b).Count, c)", 3)]
        [InlineData("\"X\", F<A>.X, G<B>.Y)", 3)]
        [InlineData("\"X\", a < b, c > d)", 3)]
        [InlineData("\"X\", a<b ? 1 : 2, c>d ? 1 : 2)", 3)]
        [InlineData("\"X, Y\", new[] { 1, 2 }, ',')", 3)]
        public void ACallsValuesAreCountedAsCSharpReadsThem(string call, int arguments) => Assert.Equal(arguments, Arguments(call, 0).Count);

        /// <summary>
        /// The code's calls against the texts: L10n.Format with fewer values than the text has throws when it is shown, one with
        /// more leaves something out, and L10n.Get of a text with values shows "{0}". The names a call picks between
        /// (<c>on ? "A" : "B"</c>) are each checked; a name worked out elsewhere can't be.
        /// </summary>
        [Fact]
        public void The_code_gives_every_text_the_values_it_takes()
        {
            var english = EnglishTexts();
            var problems = new List<string>();
            int formats = 0;
            foreach (var (path, lines) in ElevatedScripts.Sources())
            {
                string code = string.Join("\n", lines);
                foreach (Match call in Regex.Matches(code, @"L10n\.(Get|Format)\("))
                {
                    var arguments = Arguments(code, call.Index + call.Length);
                    if (arguments.Count == 0) continue;
                    bool format = call.Groups[1].Value == "Format";
                    // string.Format(L10n.Get("X"), …) fills it in itself.
                    bool filledInOutside = Regex.IsMatch(code[Math.Max(0, call.Index - 80)..call.Index], @"Format\(\s*([\w.]+,\s*)?$");
                    foreach (Match quoted in Regex.Matches(arguments[0], @"""([^""\\]+)"""))
                    {
                        string name = quoted.Groups[1].Value;
                        if (!english.TryGetValue(name, out var text))
                        {
                            if (arguments[0] == quoted.Value) problems.Add($"{path}: there is no text {name}, so nothing shows");
                            continue;
                        }
                        int needed = ValuesNeeded(text), given = arguments.Count - 1;
                        if (format) formats++;
                        if (format && needed != given) problems.Add($"{path}: {name} takes {needed} value(s) but is given {given}: \"{text}\"");
                        if (!format && needed > 0 && !filledInOutside) problems.Add($"{path}: {name} is shown without its values: \"{text}\"");
                    }
                }
            }
            Assert.True(formats > 400, $"Only {formats} L10n.Format calls were found; the search no longer matches the code.");
            Assert.True(problems.Count == 0, string.Join("\n", problems));
        }

        /// <summary>A call's arguments from just after its opening bracket, split at the commas that are its own.</summary>
        private static List<string> Arguments(string code, int from)
        {
            var arguments = new List<string>();
            int depth = 0, start = from;
            for (int i = from; i < code.Length; i++)
            {
                char c = code[i];
                if (c is '"' or '\'')
                {
                    for (i++; i < code.Length && code[i] != c; i++) if (code[i] == '\\') i++;
                }
                else if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}') depth--;
                else if (c == '<' && i > from && (char.IsLetterOrDigit(code[i - 1]) || code[i - 1] == '_')) i = TypesEnd(code, i);
                else if (c == ',' && depth == 0) { arguments.Add(code[start..i].Trim()); start = i + 1; }
                if (depth < 0) { arguments.Add(code[start..i].Trim()); break; }
            }
            return arguments;
        }

        /// <summary>Where a generic's types from the &lt; at <paramref name="open"/> end, or the &lt; itself when it is a comparison: C# tells them apart by what follows.</summary>
        private static int TypesEnd(string code, int open)
        {
            int depth = 0;
            for (int i = open; i < code.Length && (char.IsLetterOrDigit(code[i]) || "_.,?[]<> \n".Contains(code[i])); i++)
            {
                if (code[i] == '<') depth++;
                else if (code[i] == '>' && --depth == 0) return i + 1 < code.Length && "().,;:]}?[{".Contains(code[i + 1]) ? i : open;
            }
            return open;
        }
    }
}
