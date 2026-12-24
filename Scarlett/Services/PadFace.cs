using System;
using System.Text.RegularExpressions;

namespace Scarlett.Services
{
    /// <summary>Whose buttons the prompts draw.</summary>
    public enum ButtonFaces { Xbox, PlayStation, Keyboard }

    /// <summary>
    /// Whose button faces Scarlett's prompts draw. The faces follow the pad last touched — a button
    /// down, or a trigger or stick pushed past its rest, though never a pad's drift — and, until one
    /// is touched, the PlayStation face while a PlayStation pad is connected (the input poll raises
    /// <see cref="Changed"/> as the face flips; every prompt on screen draws itself again:
    /// Controls/ButtonGlyph.cs). The Xbox faces for every other pad. A key of the keyboard, and on a
    /// living-room PC the mouse, brings the keys instead (<see cref="InputHints"/>), until a pad is touched again.
    /// <para>
    /// Steam, a paddle or a mapping tool can send a key or move the pointer for a controller's button, and Windows can't tell
    /// it from the real thing. So a key counts only when no controller was in use up to <see cref="PadQuietMs"/> before it
    /// and until <see cref="SettleMs"/> after it, when it is asked about (<see cref="Settle"/>). The other way round, a
    /// controller press in the middle of a stroke of the mouse changes nothing, as with the pointer (PointerRules.InStroke).
    /// </para>
    /// Any thread; times are milliseconds on one clock (Environment.TickCount64).
    /// </summary>
    public static class PadFace
    {
        internal const long PadQuietMs = 400;
        internal const long SettleMs = 80;

        private const long Never = long.MinValue / 2;
        private static readonly object Lock = new();
        private static volatile ButtonFaces _faces;
        private static bool _playStation, _keyboard;
        // The kind of pad last touched, null until one is: the faces follow it from then on.
        private static bool? _lastUsed;
        private static long _padAt = Never, _mouseAt = Never;
        private static long? _keysAt;

        /// <summary>The faces the prompts draw now.</summary>
        public static ButtonFaces Faces => _faces;

        /// <summary>True while the prompts draw the PlayStation pad's faces.</summary>
        public static bool PlayStation => _faces == ButtonFaces.PlayStation;

        /// <summary>True while the prompts draw the keyboard's keys.</summary>
        public static bool Keyboard => _faces == ButtonFaces.Keyboard;

        /// <summary>Raised when <see cref="Faces"/> changes, from whichever thread noticed the change.</summary>
        public static event Action? Changed;

        /// <summary>What a prompt's button is called where the label is text. With the PlayStation faces L1 and
        /// R1 stand where the Xbox prompts say LB and RB, L2 and R2 where they say LT and RT; the face buttons are
        /// drawn, not spelled. With the keyboard's, the key that does what the button does (PadKeyboard). With the Xbox
        /// faces the name passes through as it is, and so does every mark the faces share (the D-pad's arrows, the
        /// sticks).</summary>
        public static string RemapText(string key) => _faces switch
        {
            ButtonFaces.PlayStation => key switch
            {
                "LB" => "L1",
                "RB" => "R1",
                "LT" => "L2",
                "RT" => "R2",
                "LB / RB" => "L1 / R1",
                "LT / RT" => "L2 / R2",
                _ => key,
            },
            ButtonFaces.Keyboard => key.Contains(" / ") ? string.Join(" / ", Array.ConvertAll(key.Split(" / "), KeyFor)) : KeyFor(key),
            _ => key,
        };

        /// <summary>The key that is this button (the first of them in PadKeyboard), as printed on it.</summary>
        private static string KeyFor(string button) => button switch
        {
            "A" => "Enter",
            "B" => "Esc",
            "LB" => "Q",
            "RB" => "E",
            "LT" => "PgUp",
            "RT" => "PgDn",
            "≡" => "M",
            "⧉" => "V",
            _ => button, // X and Y are X and Y
        };

        private static readonly Regex Named = new(@"\[(A|B|X|Y|LB|RB|LT|RT|≡|⧉)\]", RegexOptions.CultureInvariant);

        /// <summary>
        /// A sentence that names buttons ("Press [Y] to try again"): with the keys in their place while the keyboard's are the
        /// faces showing, otherwise with the names as they are written.
        /// </summary>
        internal static string InWords(string text) =>
            text.Contains('[') ? Named.Replace(text, m => _faces == ButtonFaces.Keyboard ? KeyFor(m.Groups[1].Value) : m.Groups[1].Value) : text;

        /// <summary>
        /// A pad showed a button down, or a trigger or stick pushed past its rest: the faces become
        /// that pad's, whichever kind it is. A pad at rest can drift, but its drift stays under the
        /// thresholds, so it cannot take the faces from the pad being used.
        /// </summary>
        internal static void Used(bool playStation) => Used(playStation, Environment.TickCount64);

        /// <param name="playStation">Null for a button that isn't a pad's own (a handheld's Command Center): the pad's faces as they were.</param>
        internal static void Used(bool? playStation, long now)
        {
            // Asked for on every reading of a controller in use, next to a game too: mostly only the time is new.
            lock (Lock)
            {
                _padAt = now;
                if (!_keyboard && (playStation == null || (_lastUsed == playStation && _playStation == playStation))) return;
            }
            Update(() =>
            {
                if (playStation is { } kind) _lastUsed = _playStation = kind;
                if (now - _mouseAt >= PointerRules.StrokeMs) _keyboard = false;
            });
        }

        /// <summary>A key that is one of Scarlett's buttons was pressed. It counts once <see cref="Settle"/> finds no controller behind it.</summary>
        internal static void KeyUsed(long now) => Update(() => _keysAt ??= now);

        /// <summary>
        /// The mouse really moved, or a button or the wheel of it was used. <paramref name="counts"/>: it brings the keys as a
        /// key does; without, it only keeps a controller press in the middle of the stroke from taking them away.
        /// </summary>
        internal static void MouseUsed(long now, bool counts) => Update(() =>
        {
            _mouseAt = now;
            if (counts && !_keyboard) _keysAt ??= now;
        });

        /// <summary>
        /// A moment after a key or the mouse: the faces become the keyboard's unless a controller was in use around then.
        /// False when it is too early to tell, and this has to be asked again.
        /// </summary>
        internal static bool Settle(long now)
        {
            bool settled = true;
            Update(() =>
            {
                if (_keysAt is not { } at) return;
                if (now - at < SettleMs) { settled = false; return; }
                _keysAt = null;
                if (_padAt < at - PadQuietMs) _keyboard = true;
            });
            return settled;
        }

        /// <summary>
        /// A pad arrived or left. Until one is touched the faces are the connected pad's, as they
        /// always were; once a PlayStation pad has been touched its faces last while one stays
        /// connected; once an Xbox pad has been touched its faces last until a PlayStation pad is
        /// touched too — which of the two unplugged beside it the listener cannot say, so the first
        /// touch of the other one settles it. The keyboard's stay: a pad connecting is not a pad used.
        /// </summary>
        internal static void Set(bool playStationConnected) => Update(() => _playStation = _lastUsed switch
        {
            true => playStationConnected, // touched last: its faces while one stays connected, the other's once it leaves
            false => false,               // touched last: its faces stay until a PlayStation pad is touched
            null => playStationConnected, // nothing touched yet: the connected pad's, as before
        });

        private static void Update(Action change)
        {
            lock (Lock)
            {
                change();
                var faces = _keyboard ? ButtonFaces.Keyboard : _playStation ? ButtonFaces.PlayStation : ButtonFaces.Xbox;
                if (faces == _faces) return;
                _faces = faces;
            }
            Changed?.Invoke();
        }

        /// <summary>Forgets which pad was last touched and which faces are drawn: the test suite's starting state.</summary>
        internal static void Reset()
        {
            _lastUsed = null;
            _playStation = _keyboard = false;
            _padAt = _mouseAt = Never;
            _keysAt = null;
            _faces = ButtonFaces.Xbox;
        }
    }
}
