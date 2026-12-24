using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Whether graphics are built into the processor, as Windows says of each adapter (DXCore, which starts no graphics
    /// device to answer). Only there do processor and graphics share the power, so only there is EPP a CPU / GPU balance.
    /// </summary>
    internal static class IntegratedGpu
    {
        private static bool _found;
        private static long _askAgainAt = long.MinValue;

        /// <summary>
        /// True on a device with integrated graphics, and when Windows doesn't say. A yes is kept; a no is asked again after
        /// a minute, as an adapter is away while its driver is being replaced.
        /// </summary>
        public static bool Present
        {
            get
            {
                if (_found || Environment.TickCount64 < _askAgainAt) return _found;
                var adapters = Adapters();
                _found = WindowsPowerRules.SharesPower(adapters);
                _askAgainAt = Environment.TickCount64 + 60_000;
                WindowsPower.LogOnce($"integrated graphics: {(_found ? "yes" : "no")} ({(adapters == null ? "Windows didn't say" : $"{adapters.Count} adapters")})");
                return _found;
            }
        }

        [DllImport("dxcore.dll")]
        private static extern int DXCoreCreateAdapterFactory(ref Guid riid, out IntPtr factory);

        private static Guid FactoryId = new("78ee5945-c36e-4b13-a669-005dd11c0f06"); // IDXCoreAdapterFactory
        private static Guid ListId = new("526c7776-40e9-459b-b711-f32ad76dfc28");    // IDXCoreAdapterList
        private static Guid AdapterId = new("f0db4c7f-fe5a-42a2-bd62-f2a6cf6fc83e"); // IDXCoreAdapter
        private static Guid Graphics = new("8c47866b-7583-450d-f0f0-6bada895af4b");  // DXCORE_ADAPTER_ATTRIBUTE_D3D11_GRAPHICS

        // Places in the COM interfaces' method tables (dxcore_interface.h), after IUnknown's three.
        private const int ReleaseSlot = 2;
        private const int CreateAdapterListSlot = 3;                   // IDXCoreAdapterFactory
        private const int GetAdapterSlot = 3, GetAdapterCountSlot = 4; // IDXCoreAdapterList
        private const int GetPropertySlot = 6;                         // IDXCoreAdapter
        private const uint IsHardware = 11, IsIntegrated = 12;         // DXCoreAdapterProperty, each a C++ bool

        /// <summary>The graphics adapters Windows has, or null when it can't be asked.</summary>
        private static unsafe List<(bool Hardware, bool Integrated)>? Adapters()
        {
            IntPtr factory = IntPtr.Zero, list = IntPtr.Zero;
            try
            {
                if (DXCoreCreateAdapterFactory(ref FactoryId, out factory) < 0 || factory == IntPtr.Zero) return null;
                var createList = (delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, Guid*, IntPtr*, int>)Slot(factory, CreateAdapterListSlot);
                Guid graphics = Graphics, listId = ListId, adapterId = AdapterId;
                if (createList(factory, 1, &graphics, &listId, &list) < 0 || list == IntPtr.Zero) return null;
                var getAdapter = (delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)Slot(list, GetAdapterSlot);
                uint count = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(list, GetAdapterCountSlot))(list);
                var adapters = new List<(bool, bool)>();
                for (uint i = 0; i < count; i++)
                {
                    IntPtr adapter = IntPtr.Zero;
                    if (getAdapter(list, i, &adapterId, &adapter) < 0 || adapter == IntPtr.Zero) continue;
                    try { adapters.Add((Is(adapter, IsHardware), Is(adapter, IsIntegrated, unsaid: true))); }
                    finally { Release(adapter); }
                }
                return adapters;
            }
            catch (Exception ex)
            {
                WindowsPower.LogOnce($"reading the graphics adapters failed: {ex.Message}");
                return null;
            }
            finally
            {
                if (list != IntPtr.Zero) Release(list);
                if (factory != IntPtr.Zero) Release(factory);
            }
        }

        /// <param name="unsaid">The answer for an adapter whose driver doesn't give one: the balance isn't hidden for that.</param>
        private static unsafe bool Is(IntPtr adapter, uint property, bool unsaid = false)
        {
            byte value = 0;
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, nuint, void*, int>)Slot(adapter, GetPropertySlot))(adapter, property, 1, &value) >= 0 ? value != 0 : unsaid;
        }

        private static unsafe IntPtr Slot(IntPtr com, int slot) => (*(IntPtr**)com)[slot];

        private static unsafe void Release(IntPtr com) => ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(com, ReleaseSlot))(com);
    }
}
