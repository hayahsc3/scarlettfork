using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    internal static class AudioOutput
    {
        internal static string? Current => DefaultId(0);

        /// <summary>
        /// The name of the device the sound plays through now, whether or not <see cref="List"/> has it: a device
        /// Windows just switched to can be missing from the enumeration a picker was built from.
        /// </summary>
        internal static string? CurrentName
        {
            get
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                try
                {
                    if (enumerator.GetDefaultAudioEndpoint(0, 0, out var endpoint) < 0) return null;
                    try { return DeviceName(endpoint); }
                    finally { Marshal.ReleaseComObject(endpoint); }
                }
                finally { Marshal.ReleaseComObject(enumerator); }
            }
        }

        internal static IReadOnlyList<(string Id, string Name)> List()
        {
            var outputs = new List<(string, string)>();
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(0, 1, out var devices)); // active render endpoints
                try
                {
                    Marshal.ThrowExceptionForHR(devices.GetCount(out uint count));
                    for (uint index = 0; index < count; index++)
                    {
                        if (devices.Item(index, out var device) < 0) continue;
                        try
                        {
                            if (device.GetId(out string id) >= 0)
                                outputs.Add((id, DeviceName(device) ?? $"Audio output {index + 1}"));
                        }
                        finally { Marshal.ReleaseComObject(device); }
                    }
                }
                finally { Marshal.ReleaseComObject(devices); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
            return outputs;
        }

        private static string? DefaultId(int role)
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                if (enumerator.GetDefaultAudioEndpoint(0, role, out var endpoint) < 0) return null;
                try { return endpoint.GetId(out string id) >= 0 ? id : null; }
                finally { Marshal.ReleaseComObject(endpoint); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }

        private static string? DeviceName(IMMDevice device)
        {
            if (device.OpenPropertyStore(0, out var properties) < 0) return null;
            try
            {
                var nameKey = new PropertyKey { Format = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
                int result = properties.GetValue(ref nameKey, out var value);
                try { return result >= 0 && value.Kind == 31 ? Marshal.PtrToStringUni(value.Pointer) : null; }
                finally { PropVariantClear(ref value); }
            }
            finally { Marshal.ReleaseComObject(properties); }
        }

        internal static void Select(string id)
        {
            // Windows does not publish a setter in MMDevice. PolicyConfig is optional, with a Sound Settings
            // fallback in the UI when a Windows build does not expose it.
            // https://github.com/tartakynov/audioswitch/blob/master/IPolicyConfig.h
            var client = new PolicyConfigClient();
            try
            {
                var policy = (IPolicyConfig)client;
                string? previous = Current;
                Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(id, 0)); // console
                int result = policy.SetDefaultEndpoint(id, 1); // multimedia
                if (result < 0 && !string.IsNullOrEmpty(previous)) policy.SetDefaultEndpoint(previous, 0);
                Marshal.ThrowExceptionForHR(result);
            }
            finally { Marshal.ReleaseComObject(client); }
        }

        // The app's one ComImport class for the MMDeviceEnumerator coclass. The runtime keys ComImport activation by
        // namespace and simple name, so a second class declared for the same coclass — CommandCenterBridge.Audio
        // carried its own — throws at `new` with "Unable to cast object of type 'MMDeviceEnumerator' to type
        // 'MMDeviceEnumerator'." whenever the other one activated first, which the bridge does on every state write
        // (it reads the volume and the mute state). Interfaces may be declared as often as you like; coclasses may
        // not. CommandCenterBridge.Audio and AudioInput borrow this class rather than declaring one of their own.
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        internal class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        // IID per mmdeviceapi.h (SDK 10.0.26100.0): 0BD7A1BE-7A1A-44DB-8397-CC5392387B5E.
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            void Activate();
            [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            void GetCount();
            void GetAt();
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }

        [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Format; public uint Id; }
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropVariant
        {
            [FieldOffset(0)] public ushort Kind;
            [FieldOffset(8)] public IntPtr Pointer;
        }

        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);

        // Borrowed by AudioInput for the same reason as MMDeviceEnumerator above: one ComImport class per coclass.
        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
        internal class PolicyConfigClient { }

        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            void GetMixFormat();
            void GetDeviceFormat();
            void ResetDeviceFormat();
            void SetDeviceFormat();
            void GetProcessingPeriod();
            void SetProcessingPeriod();
            void GetShareMode();
            void SetShareMode();
            void GetPropertyValue();
            void SetPropertyValue();
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        }
    }
}
