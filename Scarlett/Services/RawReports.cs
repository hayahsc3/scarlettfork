using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// The HID reports of one raw input message, as GetRawInputData gives them (a RAWINPUT: its header, the size and the
    /// number of the reports, the reports). Fetched once by DualSenseInput's listener and read from there by both readers.
    /// Points into the listener's own buffer, which the next message overwrites: nothing may keep it. Free of Windows
    /// calls, so the tests can check it.
    /// </summary>
    internal readonly ref struct RawReports
    {
        // RAWINPUTHEADER: type, size, device, wParam. Then RAWHID: size of a report, number of reports.
        internal static readonly int HeaderSize = 8 + 2 * IntPtr.Size;
        private static readonly int ReportsAt = HeaderSize + 8;
        private const uint TypeHid = 2;

        private readonly ReadOnlySpan<byte> _reports;
        private readonly int _size;

        private RawReports(IntPtr device, ReadOnlySpan<byte> reports, int size, int count)
        {
            Device = device;
            _reports = reports;
            _size = size;
            Count = count;
        }

        public IntPtr Device { get; }
        public int Count { get; }

        /// <summary>One report, oldest first.</summary>
        public ReadOnlySpan<byte> this[int index] => _reports.Slice(index * _size, _size);

        /// <summary>The newest report: the last one.</summary>
        public ReadOnlySpan<byte> Latest => this[Count - 1];

        /// <summary>False for anything but a HID device's message with at least one whole report.</summary>
        public static bool TryRead(ReadOnlySpan<byte> message, out RawReports reports)
        {
            reports = default;
            if (message.Length < ReportsAt || BinaryPrimitives.ReadUInt32LittleEndian(message) != TypeHid) return false;
            int size = BinaryPrimitives.ReadInt32LittleEndian(message[HeaderSize..]);
            int count = BinaryPrimitives.ReadInt32LittleEndian(message[(HeaderSize + 4)..]);
            if (size <= 0 || count <= 0 || (long)size * count > message.Length - ReportsAt) return false;
            reports = new RawReports(MemoryMarshal.Read<IntPtr>(message[8..]), message.Slice(ReportsAt, size * count), size, count);
            return true;
        }
    }
}
