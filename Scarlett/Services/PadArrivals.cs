using System;
using System.Text.RegularExpressions;

namespace Scarlett.Services
{
    /// <summary>
    /// For the log: which number Windows gave the controller ("IG_04" in its device path), how often a controller has
    /// arrived since Scarlett started, and what came right before the last time. On a Go 2 the number went up over days of
    /// sleep, Windows' touch keyboard stopped following the controller at some point, and only a restart of Windows
    /// brought both back (2026-12-23). Free of Windows calls, so the tests can check it. Any thread.
    /// </summary>
    internal sealed partial class PadArrivals
    {
        /// <summary>A controller this soon after a wake came back because of it.</summary>
        internal const long AfterWakeMs = 60_000;

        internal static readonly PadArrivals Current = new();

        private readonly object _lock = new();
        private string? _number, _model, _why;
        private int _count;
        private long _at;
        private long? _wokeAt;

        internal void Woke(long now) { lock (_lock) _wokeAt = now; }

        /// <summary>A device arrived; the line to log for an Xbox-compatible controller, else null.</summary>
        internal string? Arrived(string path, long now)
        {
            if (Parse(path) is not { } pad) return null;
            lock (_lock)
            {
                string? before = _model == null || _model == pad.Model ? null : _model;
                _why = _count == 0 ? "there when Scarlett started"
                    : before != null ? $"another model or mode ({before} before)"
                    : _wokeAt is { } woke && now - woke is >= 0 and < AfterWakeMs ? $"{(now - woke) / 1000.0:F0} s after a wake"
                    : "no wake or mode change before it";
                (_number, _model, _at) = (pad.Number, pad.Model, now);
                _count++;
                return $"controller {_model} arrived as {_number}, number {_count} since Scarlett started: {_why}";
            }
        }

        /// <summary>For a log line about the controller now.</summary>
        internal string Describe(long now)
        {
            lock (_lock)
                return _count == 0 ? "no Xbox-compatible controller seen"
                    : $"controller {_model} as {_number}, arrived {_count} time(s) since Scarlett started, last {(now - _at) / 60_000.0:F1} min ago ({_why})";
        }

        /// <summary>The model ("17EF:61EB") and number ("IG_04") in a device path; null when it isn't an Xbox-compatible controller.</summary>
        internal static (string Model, string Number)? Parse(string path)
        {
            var number = NumberIn().Match(path);
            if (!number.Success) return null;
            var model = ModelIn().Match(path);
            return (model.Success ? $"{model.Groups[1].Value}:{model.Groups[2].Value}".ToUpperInvariant() : "unknown model", number.Value.ToUpperInvariant());
        }

        [GeneratedRegex("IG_[0-9A-F]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex NumberIn();
        [GeneratedRegex("VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex ModelIn();
    }
}
