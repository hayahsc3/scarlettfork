using System;

namespace Scarlett.Services
{
    /// <summary>
    /// What makes a HID device a PlayStation pad: Sony's vendor ID, and the product IDs of the DualSense and the
    /// DualSense Edge (the same over USB and Bluetooth). Raw Input hands Scarlett a device path: a USB path names
    /// the pad itself ("vid_054c&pid_0ce6"), but a Bluetooth one may name neither, so DualSenseInput also reads
    /// the pad's own attributes through the HID driver when the path says nothing.
    /// </summary>
    internal static class DualSense
    {
        internal const ushort VendorId = 0x054C;

        /// <summary>The DualSense (CFI-ZCT1W and later), over USB and Bluetooth alike.</summary>
        internal const ushort ProductId = 0x0CE6;

        /// <summary>The DualSense Edge.</summary>
        internal const ushort EdgeProductId = 0x0DF2;

        internal static bool IsDualSense(ushort vendorId, ushort productId) =>
            vendorId == VendorId && productId is ProductId or EdgeProductId;

        /// <summary>Whether a Raw Input device path names a DualSense or a DualSense Edge.</summary>
        internal static bool IsDualSensePath(string path) =>
            path.Contains($"vid_{VendorId:X4}&pid_{ProductId:X4}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"vid_{VendorId:X4}&pid_{EdgeProductId:X4}", StringComparison.OrdinalIgnoreCase);
    }
}