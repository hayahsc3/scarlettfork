using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The kinds of core the processor has, by Windows' efficiency class: 0 alone where all are alike (a Z1 Extreme), 0 and
    /// 1 with compact or efficiency cores beside the fast ones (a Z2 Extreme, most Intel handhelds). The higher the class,
    /// the faster the core. Windows' power settings have a value of their own for each.
    /// </summary>
    internal static class ProcessorClasses
    {
        /// <summary>Windows has power settings for classes 0, 1 and 2.</summary>
        public const int Most = 3;

        private static readonly Lazy<IReadOnlyList<int>> Found = new(() =>
        {
            var classes = Read();
            DebugLogger.Log($"[WindowsPower] kinds of core: {(classes.Count == 0 ? "Windows didn't say" : string.Join(", ", classes))}");
            // Not said: the two a handheld may have. A value for cores that aren't there does nothing.
            return classes.Count == 0 ? new[] { 0, 1 } : classes;
        });

        /// <summary>The efficiency classes there are, lowest first. Never empty.</summary>
        public static IReadOnlyList<int> Present => Found.Value;

        private static List<int> Read()
        {
            try
            {
                GetSystemCpuSetInformation(null, 0, out uint length, IntPtr.Zero, 0);
                var buffer = new byte[length];
                if (length == 0 || !GetSystemCpuSetInformation(buffer, length, out length, IntPtr.Zero, 0)) return new();
                return Parse(buffer.AsSpan(0, (int)length));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[WindowsPower] reading the kinds of core failed: {ex.Message}");
                return new();
            }
        }

        /// <summary>The classes in a list of SYSTEM_CPU_SET_INFORMATION: each its size (4 bytes), type (4), then the CPU set, whose EfficiencyClass is at 18.</summary>
        internal static List<int> Parse(ReadOnlySpan<byte> list)
        {
            const int classAt = 18;
            var classes = new SortedSet<int>();
            while (list.Length > classAt)
            {
                int size = BitConverter.ToInt32(list);
                if (size <= classAt || size > list.Length) break;
                if (BitConverter.ToInt32(list[4..]) == 0 && list[classAt] < Most) classes.Add(list[classAt]); // 0: CpuSetInformation
                list = list[size..];
            }
            return classes.ToList();
        }

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemCpuSetInformation([Out] byte[]? information, uint length, out uint returned, IntPtr process, uint flags);
    }
}
