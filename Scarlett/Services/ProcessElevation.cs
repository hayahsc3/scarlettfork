using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>Whether a program runs as administrator, as Task Manager's Elevated column reads it.</summary>
    internal static class ProcessElevation
    {
        /// <summary>Null when it can't be read: the program is gone, or doesn't let itself be looked at.</summary>
        internal static bool? Of(uint pid)
        {
            var process = OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, pid);
            if (process == IntPtr.Zero) return null;
            try { return Of(process, out _); }
            finally { CloseHandle(process); }
        }

        /// <summary>The same for a process handle (TokenElevation), with Windows' error when it can't be read.</summary>
        internal static bool? Of(IntPtr process, out int error)
        {
            error = 0;
            if (!OpenProcessToken(process, 0x0008 /*TOKEN_QUERY*/, out var token)) { error = Marshal.GetLastWin32Error(); return null; }
            try
            {
                if (GetTokenInformation(token, 20 /*TokenElevation*/, out int elevation, sizeof(int), out _)) return elevation != 0;
                error = Marshal.GetLastWin32Error();
                return null;
            }
            finally { CloseHandle(token); }
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);
    }
}
