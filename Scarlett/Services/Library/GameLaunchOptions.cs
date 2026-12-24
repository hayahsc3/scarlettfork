using Scarlett.Models;
using Scarlett.Services.Downloads;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Scarlett.Services.Library
{
    /// <summary>User arguments live in settings so store scans can replace their game records freely.</summary>
    internal static partial class GameLaunchOptions
    {
        internal static string? Get(Game game) => SettingsStore.Data.GameLaunchOptions.GetValueOrDefault(game.Key);

        internal static void Set(Game game, string? options)
        {
            var saved = SettingsStore.Data.GameLaunchOptions;
            if (SettingsStore.Clean(options) is { } value) saved[game.Key] = value;
            else saved.Remove(game.Key);
            SettingsStore.Save();
        }

        internal static bool Supports(Game game)
        {
            if (game.Source == GameSource.Epic) return Legendary.IsInstalled;
            return game.LaunchKind switch
            {
                LaunchKind.Exe => Path.GetExtension(game.LaunchTarget).ToUpperInvariant() is ".EXE" or ".LNK" or ".BAT" or ".CMD",
                LaunchKind.Aumid => true,
                LaunchKind.Uri => SteamAppId(game) != null,
                _ => false,
            };
        }

        internal static string LegendaryCommand(Game game, string options, bool skipVersionCheck = false)
        {
            // AppName comes from the Epic manifest. Keep it a single argument and put game options after the separator.
            if (game.SourceId.Length == 0 || !game.SourceId.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
                throw new InvalidOperationException(L10n.Get("LaunchOptionsUnavailable"));
            return $"launch{(skipVersionCheck ? " --skip-version-check" : "")} -- {game.SourceId} {options}";
        }

        // ACTIVATEOPTIONS: no error dialog, no splash screen, not brought to the foreground.
        private const uint AoNoErrorUi = 0x2, AoNoSplashScreen = 0x4, AoNoForeground = 0x10000;

        /// <param name="quiet">Started in the background (a helper, not a game): no error dialog, splash or focus.</param>
        internal static void ActivatePackagedApp(string appId, string options, bool quiet = false)
        {
            var manager = (IApplicationActivationManager)new ApplicationActivationManager();
            try
            {
                if (!quiet) CoAllowSetForegroundWindow(manager, IntPtr.Zero);
                manager.ActivateApplication(appId, options, quiet ? AoNoErrorUi | AoNoSplashScreen | AoNoForeground : 0, out _);
            }
            finally { Marshal.ReleaseComObject(manager); }
        }

        [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
        private class ApplicationActivationManager { }

        [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationActivationManager
        {
            void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
                [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out uint processId);
        }

        [DllImport("ole32.dll")]
        private static extern int CoAllowSetForegroundWindow([MarshalAs(UnmanagedType.IUnknown)] object manager, IntPtr reserved);
    }
}
