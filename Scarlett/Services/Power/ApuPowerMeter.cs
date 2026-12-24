using Scarlett.Models;
using Scarlett.Services.Devices;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The APU's power from Windows' "Energy Meter" counters, wherever this device has it (<see cref="ApuMeterRules"/>).
    /// Each reader keeps its own, since the counter gives the average since that counter was last read. Used by one
    /// thread at a time, off the UI thread: listing the meters and the first read can be slow.
    /// </summary>
    internal sealed class ApuPowerMeter : IDisposable
    {
        private const string Category = "Energy Meter", Counter = "Power";
        /// <summary>How long until a device without a reading is asked again, and one whose reading failed after working.</summary>
        private const long NoMeterMs = 60_000, FailedMs = 5_000;
        /// <summary>A line said again after this long, so a meter that drops at every sleep shows in the log.</summary>
        private const long SayAgainMs = 10 * 60_000;
        /// <summary>Reads that only gave 0 before the log says the channel isn't filled (about a minute at the overlay's pace).</summary>
        private const int ZerosToSay = 60;
        private static readonly Dictionary<string, long> Said = new();

        private PerformanceCounter? _counter;
        private ApuMeterReadings _readings = new();
        private string? _instance;
        private int _zeros;
        /// <summary>This reader has had a real value: a failure then is likely brief (around sleep), so it is tried again soon.</summary>
        private bool _wasLive;
        private long _nextTry;

        /// <summary>The APU's power now (W), or null without a reading.</summary>
        internal double? Watts()
        {
            if (_counter == null && Environment.TickCount64 < _nextTry) return null;
            try
            {
                if (_counter == null)
                {
                    if (Choose() is not { } instance)
                    {
                        _nextTry = Environment.TickCount64 + NoMeterMs;
                        return null;
                    }
                    _readings = new();
                    _zeros = 0;
                    _instance = instance;
                    _counter = new PerformanceCounter(Category, Counter, instance, readOnly: true);
                }
                double? watts = _readings.Take(_counter.NextValue());
                if (_readings.Live) _wasLive = true;
                else if (++_zeros == ZerosToSay) Say($"no reading: \"{_instance}\" is listed but has only read 0");
                return watts;
            }
            catch (Exception ex)
            {
                Say($"no reading: {ex.Message}");
                Dispose();
                _nextTry = Environment.TickCount64 + (_wasLive ? FailedMs : NoMeterMs);
                return null;
            }
        }

        public void Dispose()
        {
            try { _counter?.Dispose(); } catch { }
            _counter = null;
        }

        /// <summary>The instance to read, said in the log with what else was listed. Null when none is the APU's.</summary>
        private static string? Choose()
        {
            var instances = PerformanceCounterCategory.Exists(Category)
                ? new PerformanceCounterCategory(Category).GetInstanceNames().Where(name => name.Length > 0).ToArray()
                : Array.Empty<string>();
            bool packageIsApu = !DeviceProfile.IsLivingRoom || Handheld.Current.Family != HandheldFamily.Generic;
            string? instance = ApuMeterRules.Pick(instances, packageIsApu);
            Say(instance != null
                ? $"read from \"{Category}\" / \"{instance}\" (listed: {ApuMeterRules.Listed(instances)})"
                : $"no reading: no \"{Category}\" counter is the APU's (listed: {ApuMeterRules.Listed(instances)}); the limit check uses "
                    + "the whole device's draw. Windows' \"Power Meter\" is the battery's, not the APU's");
            return instance;
        }

        /// <summary>
        /// A line goes in the log once for all readers, however often they try again, and again only after
        /// <see cref="SayAgainMs"/>.
        /// </summary>
        private static void Say(string line)
        {
            long now = Environment.TickCount64;
            lock (Said)
            {
                if (Said.TryGetValue(line, out long at) && now - at < SayAgainMs) return;
                Said[line] = now;
            }
            DebugLogger.Log($"[Power] APU power: {line}");
        }
    }
}
