using System;
namespace Scarlett.Services.Power
{
    /// <summary>
    /// The PowerShell that <see cref="ArmouryCrateServices"/> runs as administrator to switch Armoury Crate off or back
    /// on. Kept apart from the code that runs it so the script can be checked without an Ally. Its services are switched
    /// with <see cref="ServiceScripts"/>, which never waits on their cooperation: Armoury Crate's service can leave a stop
    /// request unanswered for minutes.
    /// </summary>
    internal static class ArmouryCrateScripts
    {
        // The services that apply Armoury Crate's operating modes and power limits, and the programs that go with them.
        internal static readonly string[] Services = { "ArmouryCrateSEService", "ArmouryCrateControlInterface" };
        internal static readonly string[] Processes = { "ArmouryCrateSE", "ArmouryCrateSE.Service", "ArmouryCrateSE.UserSessionHelper" };

        internal const int StopGraceSeconds = ServiceScripts.StopGraceSeconds, EndSeconds = ServiceScripts.EndSeconds;
        internal const int StartSeconds = ServiceScripts.StartSeconds;

        internal const string ArmouryCrateWidget = "B9ECED6F.ASUSCommandCenter_qmba6cd70vzyy";
        private const string GamingKey = @"HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\GamingConfiguration";
        private const string SaveKey = @"HKLM:\SOFTWARE\Scarlett";

        /// <summary>
        /// Whether a package full name (Name_Version_Architecture_ResourceId_PublisherId) belongs to a package family
        /// (Name_PublisherId).
        /// </summary>
        internal static bool PackageInFamily(string? packageFullName, string? family)
        {
            if (string.IsNullOrEmpty(packageFullName) || string.IsNullOrEmpty(family)) return false;
            int split = family.LastIndexOf('_');
            if (split <= 0 || split == family.Length - 1) return false;
            string name = family[..split], publisher = family[(split + 1)..];
            return packageFullName.Length > name.Length + publisher.Length + 2
                && packageFullName.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase)
                && packageFullName.EndsWith("_" + publisher, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The device widget slot left of Home in Game Bar is the OEMGameBarWidget setting. Scarlett's widget goes there
        /// (remembering what was there) unless the maker's software gets the device back, which puts that back.
        /// Whether the widget is installed is decided by the app, unelevated, for the player's own account: the elevated
        /// script may run as another account (a standard user approving the prompt with an administrator's password),
        /// where Get-AppxPackage would not see the player's widget and the slot would silently keep the maker's.
        /// The key is created only when missing: New-Item -Force on a registry key that exists replaces it, and with it
        /// what else Scarlett keeps there (the rule saved by Sleep.PowerButtonAccess, earlier in the same handoff).
        /// </summary>
        /// <param name="widgetInstalled">Scarlett's widget is installed for the player. Without it the slot stays as it is
        /// when Scarlett takes the device (an empty or dead slot is no better than the maker's).</param>
        /// <param name="widgetFamily">Scarlett's widget package family.</param>
        /// <param name="makersWidget">What goes back in the slot when nothing was remembered: the maker's own widget,
        /// or null to leave the slot empty (a device whose maker has none).</param>
        internal static string SlotScript(bool scarlett, bool widgetInstalled, string widgetFamily, string? makersWidget = ArmouryCrateWidget) => scarlett
            ? (widgetInstalled
                ? $"$cur = (Get-ItemProperty '{GamingKey}').OEMGameBarWidget; " +
                  $"if ($cur -and $cur -ne '{widgetFamily}') {{ if (-not (Test-Path '{SaveKey}')) {{ New-Item '{SaveKey}' -Force | Out-Null }}; Set-ItemProperty '{SaveKey}' SavedOEMGameBarWidget $cur }}; " +
                  $"Set-ItemProperty '{GamingKey}' OEMGameBarWidget '{widgetFamily}'"
                : "")
            : $"$saved = (Get-ItemProperty '{SaveKey}' -ErrorAction SilentlyContinue).SavedOEMGameBarWidget; " +
              (makersWidget != null
                  ? $"if (-not $saved) {{ $saved = '{makersWidget}' }}; Set-ItemProperty '{GamingKey}' OEMGameBarWidget $saved"
                  : $"if ($saved) {{ Set-ItemProperty '{GamingKey}' OEMGameBarWidget $saved }} else {{ Remove-ItemProperty '{GamingKey}' OEMGameBarWidget -ErrorAction SilentlyContinue }}");

        /// <summary>
        /// Between the prompt's approval and Armoury Crate's services starting, in ms: Scarlett takes its own button
        /// mapping off the controller in it when Armoury Crate gets the buttons (PowerService.BeginHandingButtons). It
        /// reads the script's progress about every 150 ms, and afterwards it could write over Armoury Crate's mapping.
        /// </summary>
        internal const int GiveBackPause = 700;

        /// <param name="enabled">Armoury Crate's services on (it gets the device) or off.</param>
        /// <param name="slotScript">Puts Scarlett's widget in Game Bar's device slot, or what was there before back.</param>
        /// <param name="others">What switches the third-party apps off, or the one that gets the device on
        /// (<see cref="ControlSoftware"/>). Runs after Armoury Crate's own change, inside the same rollback.</param>
        internal static string ChangeScript(bool enabled, string slotScript, string others = "") => $$"""
            $ErrorActionPreference = 'Stop'
            {{ServiceScripts.Setup(Services, Processes)}}
            $enable = {{(enabled ? "$true" : "$false")}}
            try {
                {{(enabled ? $"Start-Sleep -Milliseconds {GiveBackPause}" : "")}}
                Step '{{(enabled ? "maker-on" : "maker-off")}}'
                if ($enable) {
                    {{ServiceScripts.Start("Armoury Crate did not start")}}
                } else {
                    {{ServiceScripts.Stop}}
                }
                {{others}}
                Step 'widget'
                {{slotScript}}
            } catch {
                {{ServiceScripts.Rollback}}
                exit 1
            }
            # Game Bar may be closed already. Its refresh can't change the result of the handoff.
            Get-Process -Name GameBar -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            exit 0
            """;
    }
}
