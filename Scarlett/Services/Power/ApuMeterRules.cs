using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Which of the "Energy Meter" counters' instances is the APU's power. Windows lists one per energy meter channel
    /// (Energy Metering Interface), and their names depend on the processor and its drivers:
    /// - "Apu Power": AMD's own channel, on a Legion Go 2 for one.
    /// - "RAPL_Package0_PKG": the processor's package counter, which Windows 11's own processor driver publishes. It
    ///   covers the cores and the integrated graphics, so on a handheld it is the APU (GoPilot reads it on a Legion Go S).
    /// Parts of the chip ("RAPL_Package0_PP0", "..._Core3_CORE", "VDDCR_SOC") are not the APU's power, and neither is a
    /// name nobody documents ("Current Socket"): then there is no reading, and the log lists the names.
    ///
    /// The "Power Meter" counters ("Power Meter (0)", "_Total") are never the APU: that is Windows' power meter device,
    /// which on a handheld is the battery (ACPI PNP0C0A) with what the whole device draws from it, and 0 plugged in.
    /// Scarlett shows that figure as the total draw, from the battery itself.
    /// Free of Windows calls so it can be tested; ApuPowerMeter reads the counter.
    /// </summary>
    internal static class ApuMeterRules
    {
        private static readonly Regex Package = new(@"^RAPL_Package\d+_PKG$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The instance to read as the APU's power, as Windows spells it, or null when none is.</summary>
        /// <param name="instances">The names Windows lists, in any order and case.</param>
        /// <param name="packageIsApu">
        /// Whether the processor package is this device's APU: on a handheld. A living-room PC's is a processor beside a
        /// graphics card, which "APU" would misname.
        /// </param>
        internal static string? Pick(IReadOnlyCollection<string> instances, bool packageIsApu)
        {
            if (instances.FirstOrDefault(name => name.Equals("Apu Power", StringComparison.OrdinalIgnoreCase)) is { } apu) return apu;
            if (!packageIsApu) return null;
            // With several packages, one of them is not the whole.
            var packages = instances.Where(name => Package.IsMatch(name)).Take(2).ToList();
            return packages.Count == 1 ? packages[0] : null;
        }

        /// <summary>The names for the log, without the one-per-core channels: "none" for an empty list.</summary>
        internal static string Listed(IReadOnlyCollection<string> instances)
        {
            var names = instances.Where(name => !name.EndsWith("_CORE", StringComparison.OrdinalIgnoreCase)).Take(12).ToList();
            int more = instances.Count - names.Count;
            return names.Count == 0 && more == 0 ? "none" : string.Join(", ", names.Append(more > 0 ? $"{more} more" : null).Where(name => name != null));
        }
    }

    /// <summary>
    /// One meter's values (mW) as watts. Nothing until the first one above 0: the counter's first value is always 0, and
    /// a channel the processor lists but never fills stays at 0, which must not pass for a real reading (the limit check
    /// would find every limit held instead of falling back on the whole device's draw).
    /// </summary>
    internal sealed class ApuMeterReadings
    {
        /// <summary>The meter has given a real value.</summary>
        internal bool Live { get; private set; }

        internal double? Take(double milliwatts)
        {
            if (milliwatts > 0) Live = true;
            return Live ? milliwatts / 1000.0 : null;
        }
    }
}
