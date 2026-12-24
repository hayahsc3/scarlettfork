namespace Scarlett.Services
{
    /// <summary>
    /// What a log needs to say why the controller doesn't move on Windows' touch keyboard while something is typed in
    /// Scarlett: who had the screen, whether Scarlett held Windows' controller keys back, what desktop controls decided,
    /// and whether presses reached Scarlett at all. Windows takes the controller for its keyboard, so none reaching
    /// Scarlett is how it should be, and without this a log looks the same whether the keyboard moves or not. Free of
    /// Windows calls, so the tests can check it.
    /// </summary>
    internal sealed class TypingWatch
    {
        /// <summary>One look. <paramref name="Read"/> and <paramref name="Reported"/>: a button, trigger or stick is pressed as
        /// Windows.Gaming.Input reads it, and by the controller's own reports; <paramref name="A"/>: one of them says A. <paramref name="Opener"/>: who opened the keyboard.</summary>
        internal readonly record struct Look(bool KeyboardUp, string Front, string Mute, string Desktop, bool Read, bool Reported, bool A = false, string Opener = "");

        /// <summary>Changes logged for one typing at most.</summary>
        internal const int MaxLines = 8;
        /// <summary>A character this soon after an A press was typed with it.</summary>
        internal const long AfterAMs = 500;

        private (bool Up, string Front, string Mute, string Desktop, string Opener)? _before;
        private bool _read, _reported, _a;
        private long? _aAt;
        private long _upSince;
        private int _lines;

        /// <summary>Presses that began while the keyboard was up.</summary>
        internal int Reads { get; private set; }
        internal int Reports { get; private set; }
        internal long UpMs { get; private set; }
        /// <summary>A presses, the characters that arrived, and those right after an A press. Only counted: the text is never kept or logged.</summary>
        internal int APresses { get; private set; }
        internal int Characters { get; private set; }
        internal int AfterA { get; private set; }

        /// <summary>This many characters arrived in the box. Take a look first, so an A press at the same moment is known.</summary>
        internal void Typed(int count, long now)
        {
            if (count <= 0 || _before is not { Up: true }) return;
            Characters += count;
            if (_aAt is { } at && now - at <= AfterAMs) AfterA += count;
        }

        /// <summary>Takes a look; the line to log when something other than the presses changed, else null.</summary>
        internal string? Step(Look look, long now)
        {
            bool wasUp = _before is { Up: true };
            if (wasUp)
            {
                UpMs += now - _upSince;
                if (look.Read && !_read) Reads++;
                if (look.Reported && !_reported) Reports++;
                if (look.A && !_a)
                {
                    APresses++;
                    _aAt = now;
                }
            }
            _upSince = now;
            (_read, _reported, _a) = (look.Read, look.Reported, look.A);
            var state = (look.KeyboardUp, look.Front, look.Mute, look.Desktop, look.KeyboardUp ? look.Opener : "");
            if (_before == state) return null;
            _before = state;
            if (_lines++ >= MaxLines) return null;
            return $"keyboard {(look.KeyboardUp ? look.Opener.Length > 0 ? $"up (opened by {look.Opener})" : "up" : "not up")}, in front: {look.Front}, Windows' controller keys {look.Mute}, desktop controls {look.Desktop}";
        }

        /// <summary>For the end of the typing.</summary>
        internal string Summary(int pads) =>
            $"keyboard up {UpMs / 1000.0:F1} s; presses meanwhile: {Reads} read by Windows.Gaming.Input, {Reports} in the controller's own reports, {APresses} of A; characters meanwhile: {Characters}, {AfterA} right after A; {pads} gamepad(s) listed";
    }
}
