using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace Scarlett.Layout
{
    /// <summary>
    /// How a layout reads the values it binds, free of XAML so the tests hold it: whether a <c>when</c> shows its node,
    /// how a feed's value is shown as text, and the literals a layout writes (colors and star lengths). Written by hand,
    /// without regular expressions, so nothing is compiled when the first layout is read.
    /// </summary>
    internal static class LayoutValues
    {
        /// <summary>Whether a <c>when</c> shows its node for this value of its feed or field.</summary>
        public static bool Shows(LayoutValue? @is, bool not, object? value)
        {
            bool result = @is == null ? HasValue(value) : Equal(value, @is);
            return not ? !result : result;
        }

        /// <summary>
        /// Whether a value counts as there: not null, false, zero, empty text or an empty list. Any other object (a game,
        /// a word like a placement) counts as there.
        /// </summary>
        public static bool HasValue(object? value) => value switch
        {
            null => false,
            bool b => b,
            string s => s.Length > 0,
            Enum => true,
            int i => i != 0,
            long l => l != 0,
            double d => d != 0,
            float f => f != 0,
            ICollection c => c.Count > 0,
            IEnumerable e => e.GetEnumerator().MoveNext(),
            _ => true,
        };

        /// <summary>
        /// The item at a list's pick: the <paramref name="place"/> a selected feed gives, in the list an items feed gives;
        /// null for a place outside it (Home's Full library place, after the last game) or a value that isn't a list.
        /// </summary>
        public static object? ItemAt(object? items, object? place) => place is int index ? ItemAt(items, index) : null;

        /// <summary>
        /// The item at <paramref name="index"/> in the list an items feed gives; null outside it or for a value that isn't
        /// a list. A list of objects (the Library's listing too) is read by place, with nothing allocated.
        /// </summary>
        public static object? ItemAt(object? items, int index)
        {
            if (index < 0) return null;
            switch (items)
            {
                case IList list: return index < list.Count ? list[index] : null;
                case IReadOnlyList<object> read: return index < read.Count ? read[index] : null;
                case IEnumerable all and not string:
                    foreach (var item in all)
                        if (index-- == 0) return item;
                    return null;
                default: return null;
            }
        }

        /// <summary>How many items the list an items feed gives holds; 0 for a value that isn't a list.</summary>
        public static int CountOf(object? items)
        {
            switch (items)
            {
                case ICollection collection: return collection.Count;
                case IReadOnlyCollection<object> read: return read.Count;
                case IEnumerable all and not string:
                    int count = 0;
                    foreach (var _ in all) count++;
                    return count;
                default: return 0;
            }
        }

        /// <summary>Whether a value equals what a <c>when</c>'s <c>is</c> gives: a word is compared with text or a word's name, a number with a number.</summary>
        public static bool Equal(object? value, LayoutValue @is) => @is.Kind switch
        {
            ValueKind.Null => value == null,
            ValueKind.Bool => value is bool b && b == @is.Bool,
            ValueKind.Number => Number(value) is double n && n.Equals(@is.Number),
            ValueKind.String => value switch
            {
                string s => string.Equals(s, @is.Text, StringComparison.Ordinal),
                Enum e => string.Equals(Word(e), @is.Text, StringComparison.Ordinal),
                _ => false,
            },
            _ => false,
        };

        /// <summary>A feed's value as a <c>text</c> shows it: text as it is, a number in the player's format, a word by its name, nothing for anything else.</summary>
        public static string Text(object? value) => value switch
        {
            null => "",
            string s => s,
            Enum e => Word(e),
            int or long or double or float => Convert.ToString(value, CultureInfo.CurrentCulture) ?? "",
            _ => "",
        };

        /// <summary>A word's name as layouts write it: its C# name with a lowercase first letter (Strip → strip).</summary>
        public static string Word(Enum value)
        {
            string name = value.ToString();
            return name.Length == 0 || char.IsLower(name[0]) ? name : char.ToLowerInvariant(name[0]) + name[1..];
        }

        private static double? Number(object? value) => value switch
        {
            int i => i,
            long l => l,
            double d => d,
            float f => f,
            _ => null,
        };

        /// <summary>Reads <c>#RRGGBB</c> or <c>#AARRGGBB</c> into an ARGB value (opaque when no alpha is given).</summary>
        public static bool TryParseColor(string? text, out uint argb)
        {
            argb = 0;
            if (text == null || text.Length is not (7 or 9) || text[0] != '#') return false;
            uint value = 0;
            for (int i = 1; i < text.Length; i++)
            {
                int digit = HexDigit(text[i]);
                if (digit < 0) return false;
                value = (value << 4) | (uint)digit;
            }
            argb = text.Length == 7 ? 0xFF000000u | value : value;
            return true;
        }

        private static int HexDigit(char c) => c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => -1,
        };

        /// <summary>Reads a star length (<c>*</c>, <c>2*</c>, <c>1.5*</c>) into its share; false for anything else.</summary>
        public static bool TryParseStar(string? text, out double share)
        {
            share = 0;
            if (string.IsNullOrEmpty(text) || text[^1] != '*') return false;
            if (text.Length == 1)
            {
                share = 1;
                return true;
            }
            string number = text[..^1];
            // Digits, optionally one point with digits after it: no sign, exponent or spaces.
            int point = number.IndexOf('.');
            for (int i = 0; i < number.Length; i++)
                if (i != point && !char.IsAsciiDigit(number[i])) return false;
            if (point == 0 || point == number.Length - 1) return false;
            return double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out share);
        }
    }
}
