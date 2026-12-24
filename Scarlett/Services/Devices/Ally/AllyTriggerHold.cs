using System;
using System.IO;
using PairMapping = Scarlett.Services.Devices.AllyChipWrites.PairMapping;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The triggers' pair on an Ally's controller chip. Scarlett writes it only to keep a trigger from the game while a
    /// Secondary-function paddle is held (SecondarySilence): the trigger then types a stand-in key instead of being a
    /// trigger. The chip keeps what it is told, also after Scarlett is gone, and a trigger that types a key is no trigger
    /// in any game. So this remembers from the moment before such a write until the chip took the triggers back as
    /// themselves (<see cref="Away"/>), and every mapping write in between carries them back unless it holds them.
    /// It holds them only when <c>promise</c> says that somebody brings them back should Scarlett end first
    /// (AllyTriggerReturn). A pair that was never held is never written.
    /// <para>
    /// That the chip takes this pair is known from other software for these devices (Handheld Daemon, G-Helper and the
    /// Linux hid-asus Ally driver write it with every mapping: pair 9, LT then RT). Unverified by Scarlett on a device.
    /// </para>
    /// Pure: the tests check it. Not thread-safe but for <see cref="Away"/>: AllyController calls it under its lock.
    /// </summary>
    internal sealed class AllyTriggerHold
    {
        /// <summary>The pair's number: LT first, RT second.</summary>
        internal const byte Pair = 0x09;

        private readonly Func<bool> _promise;
        private readonly Action _returned;
        private volatile bool _away;

        internal AllyTriggerHold(Func<bool> promise, Action returned)
        {
            _promise = promise;
            _returned = returned;
        }

        /// <summary>The chip may have a trigger typing a key.</summary>
        internal bool Away => _away;

        /// <summary>A run of Scarlett before this one may have left them so.</summary>
        internal void FoundAway() => _away = true;

        /// <summary>What a mapping write puts in the pair: <paramref name="held"/> (null: nothing is to be held), the triggers as themselves, or null to leave the pair out.</summary>
        internal PairMapping? For(PairMapping? held)
        {
            if (held is { } wanted && wanted != AllyChipReports.TriggersThemselves && _promise())
            {
                _away = true;
                return wanted;
            }
            return _away ? AllyChipReports.TriggersThemselves : null;
        }

        /// <summary>The chip took this for the pair.</summary>
        internal void Taken(PairMapping mapping)
        {
            if (!_away || mapping != AllyChipReports.TriggersThemselves) return;
            _away = false;
            _returned();
        }
    }

    /// <summary>
    /// What Scarlett tells the process that brings the triggers back (AllyTriggerReturn), one line each time: whether they
    /// are held. The end of the input is Scarlett's end. Pure: the tests check it.
    /// </summary>
    internal static class AllyTriggerGuardRules
    {
        /// <summary>The switch that starts Scarlett.exe as that process, followed by the folder of Scarlett's note.</summary>
        internal const string Flag = "--trigger-guard";
        internal const string Held = "held", Back = "back";

        internal static bool IsGuardLaunch(string[] args) => args.Length == 2 && args[0] == Flag;

        /// <summary>Reads until Scarlett is gone, then says whether the triggers were still held. A line it doesn't know counts for nothing.</summary>
        internal static bool HeldAtTheEnd(TextReader fromScarlett)
        {
            bool held = false;
            while (fromScarlett.ReadLine() is { } line)
                if (line is Held or Back) held = line == Held;
            return held;
        }
    }
}
