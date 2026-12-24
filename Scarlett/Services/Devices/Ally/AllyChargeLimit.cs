using Scarlett.Services.Power;

namespace Scarlett.Services.Devices
{
    /// <summary>The Ally's charge limit, written through ASUS's ACPI interface. The device can't be asked for it.</summary>
    internal sealed class AllyChargeLimit : IChargeLimit
    {
        /// <summary>The firmware's battery charge limit setting.</summary>
        private const uint ChargeLimitSetting = 0x00120057;

        /// <summary>The limits Armoury Crate offers too.</summary>
        internal static readonly int[] Percentages = { 60, 80, 100 };

        public int[] Choices => Percentages;
        public bool Set(int percent, System.Action<bool> answered) => AsusAcpi.Set(ChargeLimitSetting, percent);
        public string? UnsupportedReasonKey => null;
    }
}
