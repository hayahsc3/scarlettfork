using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Drivers
{
    /// <summary>A driver kept before an update (Program Files\Scarlett\DriverBackups), which can be put back.</summary>
    internal sealed record KeptDriver(string Name, string Title, string Device, string Version, string ReplacedBy, DateTime? Made, string InstanceId = "");

    /// <summary>What a device really has once an installer has finished.</summary>
    internal enum DriverVerdict
    {
        /// <summary>The driver that was installed is the one running.</summary>
        Running,
        /// <summary>Still the earlier one, and a restart is due before it can be told.</summary>
        RestartToFinish,
        /// <summary>The installer finished and changed nothing.</summary>
        Unchanged,
        /// <summary>Windows reports a problem with the device, or it has no driver.</summary>
        Problem,
        /// <summary>Windows doesn't find the device since the restart.</summary>
        Missing,
    }

    /// <summary>What can be said of a graphics driver nothing newer is offered for.</summary>
    internal enum GraphicsNews { MakersNewest, NewerThanMakers, MakerLists, MakerDidntAnswer, NotListed }

    /// <summary>
    /// What the Drivers page says is running, and when a driver may be fetched ahead. Agreed with the user (2026-12-22):
    /// an installer that ends without an error isn't proof, the device is read again; an empty answer from the maker is
    /// "couldn't check", never "nothing newer". Kept free of Windows calls for the tests.
    /// </summary>
    internal static class DriverChecks
    {
        /// <summary>
        /// Windows' problem code says the driver doesn't work. Not that: 0 (fine), 14 (a restart finishes it), 22 (turned
        /// off by the user), 45 (not connected). The install script has the same list.
        /// </summary>
        internal static bool Broken(int? problem) => problem is int code && code is not (0 or 14 or 22 or 45);

        /// <summary>
        /// What came of an install; null when the device couldn't be read. A newer driver than <paramref name="before"/>
        /// counts even if it isn't exactly <paramref name="offered"/>: a maker's package can carry another number than the
        /// driver in it.
        /// </summary>
        internal static DriverVerdict? Judge(string? before, string? now, string? offered, int? problem, bool restartDue)
        {
            if (Broken(problem)) return DriverVerdict.Problem;
            if (DriverVersion.Parse(now) is not { } running) return null;
            var was = DriverVersion.Parse(before);
            if (was == null || DriverVersion.IsNewer(running, was)) return DriverVerdict.Running;
            if (DriverVersion.Parse(offered) is { } wanted && !DriverVersion.IsNewer(wanted, running) && !DriverVersion.IsNewer(running, wanted)) return DriverVerdict.Running;
            return restartDue ? DriverVerdict.RestartToFinish : DriverVerdict.Unchanged;
        }

        /// <summary>The device has what was installed already, read before the restart that finishes it.</summary>
        internal static bool RunsAlready(DriverOffer offer, string? now) =>
            Judge(offer.Device.Version, now, DriverMatching.ShownVersion(offer.Package), null, restartDue: true) == DriverVerdict.Running;

        /// <summary>
        /// The player put back the driver this one replaced: it is still offered, but not downloaded ahead again.
        /// </summary>
        internal static bool WasPutBack(DriverOffer offer, IEnumerable<KeptDriver> kept) => kept.Any(k =>
            k.InstanceId.Equals(offer.Device.InstanceId, StringComparison.OrdinalIgnoreCase)
            && k.Version == offer.Device.Version && k.ReplacedBy == DriverScripts.Plain(offer.Package.Version));

        /// <summary>A driver from outside Windows; Windows' own basic ones keep their file name ("display.inf").</summary>
        internal static bool Makers(string? inf) => inf != null && inf.StartsWith("oem", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Whether the graphics driver's repair is offered: on a Legion Go 2, and on the Experimental channel only
        /// (<see cref="ExperimentalFeature.GraphicsDriverRepair"/>).
        /// </summary>
        internal static bool RepairOffered(UpdateChannel channel, DriverSource source, string model) =>
            source == DriverSource.Lenovo && (model is "83N0" or "83N1") && ExperimentalFeatures.IsOn(ExperimentalFeature.GraphicsDriverRepair, channel);

        /// <summary>
        /// Whether a device's version tells if the driver was installed. Windows Update also offers parts beside a device's
        /// driver, which leave its version as it was: only its graphics drivers are judged by it.
        /// </summary>
        internal static bool Judged(DriverPackage package) => package.Source != DriverSource.WindowsUpdate || package.Kind == DriverKind.Graphics;

        /// <summary>Of the maker's drivers for <paramref name="graphics"/>, the newest it lists.</summary>
        internal static DriverPackage? Listed(IEnumerable<DriverPackage> maker, InstalledDevice graphics) => maker
            .Where(p => p.Source != DriverSource.WindowsUpdate && p.Kind == DriverKind.Graphics && DriverMatching.DeviceFor(p, new[] { graphics }) != null)
            .OrderByDescending(p => DriverVersion.Parse(p.Version) ?? new Version(0, 0))
            .FirstOrDefault();

        internal static GraphicsNews News(string? installed, DriverPackage? listed, bool makerAnswered)
        {
            if (!makerAnswered) return GraphicsNews.MakerDidntAnswer;
            if (listed == null || DriverVersion.Parse(installed) is not { } have || DriverVersion.Parse(listed.Version) is not { } theirs) return GraphicsNews.NotListed;
            if (DriverVersion.IsNewer(have, theirs)) return GraphicsNews.NewerThanMakers;
            return DriverVersion.IsNewer(theirs, have) ? GraphicsNews.MakerLists : GraphicsNews.MakersNewest;
        }

        /// <summary>
        /// How a repair ended. <paramref name="removing"/>: it had begun to delete. A script that ends then without a code of
        /// its own was ended by something else, and the device may have no driver.
        /// </summary>
        internal static DriverScriptResult RepairResult(DriverScriptResult ended, bool removing) =>
            removing && ended is (DriverScriptResult.Failed or DriverScriptResult.CouldNotStart) ? DriverScriptResult.LeftBroken : ended;

        /// <summary>
        /// A driver may be downloaded ahead: on the charger, with no game running, nothing else downloading and no
        /// connection that is paid by use. Installing it is still the player's press.
        /// </summary>
        internal static bool MayFetch(bool gameRunning, bool pluggedIn, bool downloading, bool busy, bool metered) =>
            !gameRunning && pluggedIn && !downloading && !busy && !metered;
    }
}
