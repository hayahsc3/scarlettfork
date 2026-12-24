using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// Checks GitHub for a newer Scarlett release and hands a verified installer to Windows.
    /// </summary>
    public static partial class UpdateCheck
    {
        public const string ReleasesPage = "https://github.com/" + Repository + "/releases/latest";
        /// <summary>Every release, pre-releases (experimental builds) included: What's new on the Experimental channel.</summary>
        public const string AllReleasesPage = "https://github.com/" + Repository + "/releases";
        /// <summary>The Scarlett Discord server's invite (Settings → Updates and about → Scarlett on Discord).</summary>
        public const string DiscordInvite = "https://discord.gg/aXgXAAMtWu";

        private static readonly TimeSpan Interval = TimeSpan.FromHours(6);
        private static readonly HttpClient Http = CreateClient();
        private static readonly SemaphoreSlim OneAtATime = new(1, 1);
        private static DateTime _lastCheck = DateTime.MinValue;

        public static State Status { get; private set; } = State.NotChecked;

        internal static Release? AvailableRelease { get; private set; }

        public static Version Installed
        {
            get
            {
                var v = Windows.ApplicationModel.Package.Current.Id.Version;
                return new Version(v.Major, v.Minor, v.Build);
            }
        }

        /// <summary>The installed package's whole version, X.Y.Z.N: N is 0 on a stable release, the build number on an experimental one.</summary>
        internal static Version InstalledBuild
        {
            get
            {
                var v = Windows.ApplicationModel.Package.Current.Id.Version;
                return new Version(v.Major, v.Minor, v.Build, v.Revision);
            }
        }

        public static string StatusText => Status switch
        {
            State.Available => L10n.Format("0Available", AvailableRelease?.Version),
            State.MissingInstaller => L10n.Get("InstallerUnavailable"),
            State.UpToDate => L10n.Get("UpToDate"),
            State.Failed => L10n.Get("CouldntCheck"),
            _ => L10n.Get("NotCheckedYet"),
        };

        /// <summary>Returns the current status, asking GitHub first if the last check is old (or force is set).</summary>
        public static async Task<State> CheckAsync(bool force = false)
        {
            if (!force && DateTime.UtcNow - _lastCheck < Interval) return Status;
            await OneAtATime.WaitAsync();
            try
            {
                if (!force && DateTime.UtcNow - _lastCheck < Interval) return Status;
                _lastCheck = DateTime.UtcNow;
                AvailableRelease = null;

                var channel = ExperimentalFeatures.Channel;
                using var response = await Http.GetAsync(ReleasesUrl(channel));
                if (!response.IsSuccessStatusCode)
                {
                    DebugLogger.Log($"[Update] GitHub answered {(int)response.StatusCode}");
                    return Status = State.Failed;
                }

                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                (Status, AvailableRelease) = ReadAnswer(json.RootElement, InstalledBuild, RuntimeInformation.ProcessArchitecture);
                DebugLogger.Log($"[Update] {channel} channel, installed {InstalledBuild}, GitHub tag {NewestTag(json.RootElement)}: {Status}");
                return Status;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Update] check failed: {ex.Message}");
                return Status = State.Failed;
            }
            finally { OneAtATime.Release(); }
        }

        /// <summary>
        /// The installer to repair with: the channel's newest release, or this build's own when that is older (an
        /// experimental build kept after switching back to Stable).
        /// </summary>
        internal static async Task<Release?> RepairReleaseAsync()
        {
            var installed = InstalledBuild;
            using (var response = await Http.GetAsync(ReleasesUrl(ExperimentalFeatures.Channel)))
            {
                response.EnsureSuccessStatusCode();
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                if (ReadAnswer(json.RootElement, installed, RuntimeInformation.ProcessArchitecture, allowCurrent: true).Item2 is { } release)
                    return release;
            }
            if (installed.Revision <= 0) return null;
            using var own = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/tags/v{installed}");
            if (!own.IsSuccessStatusCode) return null;
            using var ownJson = JsonDocument.Parse(await own.Content.ReadAsStringAsync());
            return ReadRelease(ownJson.RootElement, installed, RuntimeInformation.ProcessArchitecture, allowCurrent: true).Item2;
        }

        /// <summary>
        /// After a change of update channel: forget the last answer and ask again, so Settings and the update dot follow
        /// the new channel's releases.
        /// </summary>
        internal static Task<State> ChannelChangedAsync() => CheckAsync(force: true);

        private static Task _cleanUp = Task.CompletedTask;

        /// <summary>
        /// Deletes the setup files earlier updates downloaded (about 110 MB each, one per version). Called once at launch,
        /// when the update that used them has finished; a setup that is still running keeps its file locked and is skipped.
        /// </summary>
        public static void CleanUpInstallers()
        {
            _cleanUp = Task.Run(() =>
            {
                try { UpdateInstallers.DeleteOld(Windows.Storage.ApplicationData.Current.TemporaryFolder.Path); }
                catch (Exception ex) { DebugLogger.Log($"[Update] cleanup failed: {ex.Message}"); }
            });
        }

        internal static async Task InstallAsync(Release release)
        {
            await _cleanUp; // never race the launch cleanup for the file about to be downloaded
            string path = Path.Combine(Windows.Storage.ApplicationData.Current.TemporaryFolder.Path,
                Path.GetFileName(release.InstallerUrl.LocalPath));
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            await RunVerifiedAsync(Http, release, path, () =>
            {
                using var process = Process.Start(new ProcessStartInfo(path, "--update") { UseShellExecute = true })
                    ?? throw new InvalidOperationException(L10n.Get("WindowsDidNotStartScarlettSetup"));
                // Setup ends Scarlett itself as it installs, without Scarlett's own close: that is no unclean exit (SafeStart).
                SafeStart.EndRun("Scarlett Setup is updating it");
            }, L10n.Get, timeout.Token);
        }

        private static HttpClient CreateClient()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Scarlett", "1.0"));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            return http;
        }
    }
}
