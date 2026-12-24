using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Drivers;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Updates and about → Drivers, on a ROG Ally or Legion Go (<see cref="DriverUpdates"/>): the newer
    /// drivers found, each installed when chosen or all at once, a newer BIOS as a link only, and the drivers kept before
    /// updates, which can be put back. Installs run in the background (the user's ruling 2026-12-12, in place of a
    /// full-screen card): each row shows its own driver's step with a spinner, the page can be left and opened again, and
    /// a toast says how it ended. Scarlett asks before restarting: it never restarts by itself. What is said to be running
    /// was read from the device (DriverChecks), after an install and again after the restart.
    /// </summary>
    internal sealed partial class UpdatesSettingsRows
    {
        private const string GlyphDriver = "";
        private const string GlyphRepair = "\uE90F";
        private PadPanel? _driversPage;
        private bool _driversRefreshQueued;

        /// <summary>The Drivers row, only on a handheld whose maker's catalog Scarlett reads.</summary>
        private PadRow[] DriverRows() => !DriverUpdates.Supported ? Array.Empty<PadRow>() : new PadRow[]
        {
            new() { Label = L10n.Get("Drivers"), Glyph = GlyphDriver, Detail = L10n.Get("DriversDescription"),
                Value = DriversStatus, OpensPage = true, Invoke = OpenDriversPage },
        };

        private static string DriversStatus() =>
            DriverUpdates.Installing ? L10n.Get("DriversInstalling")
            : DriverUpdates.Status switch
            {
                DriverUpdates.State.Checking => L10n.Get("CheckingForDriverUpdates"),
                DriverUpdates.State.Available => L10n.Format("DriverUpdatesCount0", DriverUpdates.Offers.Count),
                DriverUpdates.State.UpToDate => L10n.Get("UpToDate"),
                DriverUpdates.State.Failed => L10n.Get("CouldntCheck"),
                _ => L10n.Get("NotCheckedYet"),
            };

        private void OpenDriversPage()
        {
            var page = new PadPanel(PanelSide.Full, L10n.Get("UpdatesAndAbout"), L10n.Get("Drivers"), settingsRows: true);
            _driversPage = page;
            // The list changed (a check, an install ended): rows again, the focus kept where it was.
            Action changed = () => page.DispatcherQueue.TryEnqueue(() => { if (_driversPage == page) FillDriversPage(page, keepFocus: true); });
            // A row's step changed: the rows redrawn as they are, at most once per pass of the UI thread.
            Action progress = () =>
            {
                if (_driversRefreshQueued) return;
                _driversRefreshQueued = true;
                page.DispatcherQueue.TryEnqueue(() => { _driversRefreshQueued = false; if (_driversPage == page) page.List.RefreshValues(); });
            };
            DriverUpdates.Changed += changed;
            DriverUpdates.Progress += progress;
            page.Closed += () =>
            {
                DriverUpdates.Changed -= changed;
                DriverUpdates.Progress -= progress;
                if (_driversPage == page) _driversPage = null;
            };
            FillDriversPage(page, keepFocus: false);
            Settings.OpenPage(page, L10n.Get("Drivers"), L10n.Get(DriverUpdates.Maker == DriverSource.Lenovo ? "DriversSourcesLenovo" : "DriversSourcesAsus"));
            if (DriverUpdates.Status == DriverUpdates.State.NotChecked) _ = DriverUpdates.CheckAsync();
        }

        private void FillDriversPage(PadPanel page, bool keepFocus)
        {
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("CheckForDriverUpdates"), Glyph = "", Value = DriversStatus,
                    Detail = LastChecked(),
                    Blocked = () => DriverUpdates.Status == DriverUpdates.State.Checking ? L10n.Get("CheckingForDriverUpdates")
                        : DriverUpdates.Installing ? L10n.Get("DriverBlockedBusy") : null,
                    Invoke = () => _ = DriverUpdates.CheckAsync(force: true) },
            };
            if (DriverUpdates.RestartPending)
                rows.Add(new()
                {
                    Label = L10n.Get("RestartToFinishDrivers"), Glyph = "", Value = () => L10n.Get("RestartNow"),
                    Invoke = () => Host.Confirm(PanelSide.Full, L10n.Get("RestartToFinishDriver"), L10n.Get("RestartNow"), PowerActions.Restart),
                });

            foreach (var a in DriverUpdates.AfterRestart)
            {
                if (a.Verdict == DriverVerdict.Unchanged)
                    rows.Add(new() { Label = a.Title, Glyph = "\uE7BA", Fact = true, Detail = L10n.Format("DriverUnchanged0", a.Now) });
                else if (a.Verdict == DriverVerdict.Running)
                    rows.Add(new() { Label = a.Title, Glyph = "\uE73E", Fact = true, Value = () => L10n.Format("DriverNowRunning0", a.Now) });
                else if (a.Kept is { } earlier)
                {
                    string key = DriverUpdates.KeptKey(earlier), problem = L10n.Format(a.Verdict == DriverVerdict.Missing ? "DriverMissingPutBack0" : "DriverProblemPutBack0", earlier.Version);
                    rows.Add(new()
                    {
                        Label = a.Title, Glyph = "\uE7BA",
                        Value = () => StepText(DriverUpdates.StateOf(key), L10n.Get("PutBack")),
                        Busy = () => Spinning(DriverUpdates.StateOf(key)),
                        Note = () => FailedText(DriverUpdates.StateOf(key)) ?? problem,
                        Blocked = () => Running(DriverUpdates.StateOf(key)) ? null : Reason(FailedText(DriverUpdates.StateOf(key)) ?? problem, BlockText(DriverUpdates.Block())),
                        Invoke = () => { if (!Running(DriverUpdates.StateOf(key))) ConfirmRollBack(earlier); },
                    });
                }
                else rows.Add(new() { Label = a.Title, Glyph = "\uE7BA", Fact = true, Detail = L10n.Get(a.Verdict == DriverVerdict.Missing ? "DriverMissing" : "DriverProblem") });
            }

            var offers = DriverUpdates.Offers;
            var done = DriverUpdates.Done;
            // The graphics driver's version even when nothing newer is offered for it, so "no update" can be checked.
            if (DriverUpdates.Graphics is { Version: { } gpu } && !offers.Concat(done).Any(o => o.Package.Kind == DriverKind.Graphics))
                rows.Add(new()
                {
                    Label = L10n.Get("GraphicsDriver"), Glyph = "", Fact = true, Value = () => gpu,
                    Detail = GraphicsDetail(),
                });
            if (DriverUpdates.AmdSoftwareVersion is { } adrenalin)
                rows.Add(new() { Label = "AMD Software", Glyph = "\uE71D", Fact = true, Value = () => adrenalin, Detail = L10n.Get("AmdSoftwareComesWithDriver") });
            if (offers.Count + done.Count > 0)
            {
                rows.Add(PadRow.Section(L10n.Get("DriverUpdatesSection")));
                if (offers.Count >= 2)
                    rows.Add(new()
                    {
                        Label = L10n.Get("InstallAll"), Glyph = GlyphDriver, Detail = L10n.Format("InstallAllDetail0", offers.Count),
                        Value = () => DriverUpdates.Installing ? L10n.Get("DriverStateInstalling") : "",
                        Busy = () => DriverUpdates.Installing,
                        Blocked = () => DriverUpdates.Installing ? null : BlockText(DriverUpdates.Block()),
                        Invoke = () =>
                        {
                            if (DriverUpdates.Installing) return;
                            StartInstall(DriverUpdates.Offers);
                        },
                    });
                foreach (var offer in offers) rows.Add(OfferRow(offer));
                foreach (var offer in done)
                {
                    string key = offer.Key;
                    rows.Add(new()
                    {
                        Label = offer.Package.Title, Glyph = "", Fact = true, Detail = DriverMatching.ShownVersion(offer.Package),
                        Value = () => StepText(DriverUpdates.StateOf(key), L10n.Get("DriverStateInstalled")),
                        Note = () => RunningText(DriverUpdates.StateOf(key), offer),
                    });
                }
            }

            if (DriverUpdates.Bios is { } bios)
            {
                rows.Add(PadRow.Section(L10n.Get("Bios")));
                rows.Add(new()
                {
                    Label = L10n.Format("BiosAvailable0", bios.Version), Glyph = "",
                    Detail = L10n.Format(bios.Source == DriverSource.Lenovo ? "BiosLinkOnlyLenovo0" : "BiosLinkOnlyAsus0", bios.Installed),
                    Value = () => L10n.Get("OpenWebsite"),
                    Invoke = () => Host.OpenUri(bios.Page),
                });
            }

            var kept = DriverUpdates.Kept();
            if (kept.Count > 0)
            {
                rows.Add(PadRow.Section(L10n.Get("KeptDrivers")));
                foreach (var k in kept)
                {
                    string key = DriverUpdates.KeptKey(k);
                    rows.Add(new()
                    {
                        Label = k.Device.Length > 0 ? k.Device : k.Title, Glyph = "",
                        Detail = L10n.Format("KeptDriverDetail01", k.Version, k.ReplacedBy),
                        Value = () => StepText(DriverUpdates.StateOf(key), L10n.Get("PutBack")),
                        Busy = () => Spinning(DriverUpdates.StateOf(key)),
                        Note = () => FailedText(DriverUpdates.StateOf(key)),
                        Blocked = () => Running(DriverUpdates.StateOf(key)) ? null : Reason(FailedText(DriverUpdates.StateOf(key)), BlockText(DriverUpdates.Block())),
                        Invoke = () => { if (!Running(DriverUpdates.StateOf(key))) ConfirmRollBack(k); },
                    });
                }
            }

            if (DriverUpdates.CanRepair)
                rows.Add(new()
                {
                    Label = L10n.Get("RepairGraphicsDriver"), Glyph = GlyphRepair, Detail = L10n.Format("RepairGraphicsDetail0", MakerName()),
                    Value = () => StepText(DriverUpdates.StateOf(DriverUpdates.RepairKey), L10n.Get("Repair")),
                    Busy = () => Spinning(DriverUpdates.StateOf(DriverUpdates.RepairKey)),
                    Note = RepairNote,
                    Blocked = () => Running(DriverUpdates.StateOf(DriverUpdates.RepairKey)) ? null : Reason(RepairNote(), RepairBlocked()),
                    Invoke = () => { if (!Running(DriverUpdates.StateOf(DriverUpdates.RepairKey))) ConfirmRepair(); },
                });

            rows.Add(new() { Label = L10n.Get("DriversNote"), Glyph = "", Fact = true });
            page.List.SetRows(rows, keepFocus ? Math.Max(0, page.List.Index) : 0);
        }

        /// <summary>A newer driver: Install, or where its install is, with a spinner while it runs.</summary>
        private PadRow OfferRow(DriverOffer offer)
        {
            string key = offer.Key;
            return new()
            {
                Label = offer.Package.Title, Glyph = GlyphDriver, Detail = OfferDetail(offer),
                Value = () => StepText(DriverUpdates.StateOf(key), L10n.Get("Install")),
                Busy = () => Spinning(DriverUpdates.StateOf(key)),
                // The warning about the screen is there before the press; a driver that failed says why instead.
                Note = () => FailedText(DriverUpdates.StateOf(key))
                    ?? (SettingsStore.Data.DriversWithoutEffect.Contains(key) ? L10n.Get("DriverInstalledWithoutEffect")
                    : offer.Package.Kind == DriverKind.Graphics ? L10n.Get("GraphicsInstallWarning") : null),
                // A row whose driver is in the install running stays focusable, to read its step.
                Blocked = () => Running(DriverUpdates.StateOf(key)) ? null : Reason(FailedText(DriverUpdates.StateOf(key))
                    ?? (SettingsStore.Data.DriversWithoutEffect.Contains(key) ? L10n.Get("DriverInstalledWithoutEffect") : null), BlockText(DriverUpdates.Block())),
                Invoke = () => { if (!Running(DriverUpdates.StateOf(key))) StartInstall(new[] { offer }); },
            };
        }

        private void StartInstall(IReadOnlyList<DriverOffer> offers)
        {
            if (ThemePreview.Holds(PreviewGate.Install)) return;
            if (BlockText(DriverUpdates.Block()) is { } reason) { Host.ShowToast(reason); return; }
            // No question first: Windows' administrator prompt is the one.
            if (!DriverUpdates.Install(offers)) Host.ShowToast(L10n.Get("DriverBlockedBusy"));
        }

        private void ConfirmRollBack(KeptDriver kept)
        {
            if (ThemePreview.Holds(PreviewGate.Install)) return;
            if (BlockText(DriverUpdates.Block()) is { } reason) { Host.ShowToast(reason); return; }
            Host.Confirm(PanelSide.Full, L10n.Format("PutBackDriverQuestion01", kept.Device.Length > 0 ? kept.Device : kept.Title, kept.Version), L10n.Get("PutBack"), () =>
            {
                // Checked again: the game, the charger or a download may have changed while the question was up.
                if (BlockText(DriverUpdates.Block()) is { } now) { Host.ShowToast(now); return; }
                if (!DriverUpdates.RollBack(kept)) Host.ShowToast(L10n.Get("DriverBlockedBusy"));
            });
        }

        private static string? RepairNote() => DriverUpdates.StateOf(DriverUpdates.RepairKey) is { Step: InstallStep.Failed or InstallStep.NeedsRestart, Result: { } result } s
            ? RepairText(result, s.Now, s.Problem) : null;

        private static string? RepairBlocked() => DriverUpdates.RestartPending ? L10n.Get("RepairRestartFirst") : BlockText(DriverUpdates.Block());

        /// <summary>
        /// What a repair does, before it: the screen, the time, the restart, a picture that stays away, and what happens to
        /// AMD Software. Cancel has the focus.
        /// </summary>
        private void ConfirmRepair()
        {
            if (ThemePreview.Holds(PreviewGate.Install)) return;
            if (RepairBlocked() is { } reason) { Host.ShowToast(reason); return; }
            if (DriverUpdates.GraphicsListed is not { } listed || DriverUpdates.Graphics is not { } gpu) return;
            string title = L10n.Get("RepairGraphicsDriver"), version = DriverMatching.ShownVersion(listed);
            // It puts on what the maker lists: said when that isn't the version there is.
            string what = L10n.Format("RepairWhat012", MakerName(), version, gpu.Version ?? "");
            if (DriverVersion.Parse(version) is { } theirs && DriverVersion.Parse(gpu.Version) is { } yours)
                what += DriverVersion.IsNewer(theirs, yours) ? " " + L10n.Format("RepairMakersIsNewer0", MakerName())
                    : DriverVersion.IsNewer(yours, theirs) ? " " + L10n.Format("RepairMakersIsOlder0", MakerName()) : "";
            var page = new PadPanel(PanelSide.Full, L10n.Get("AreYouSure"), title, settingsRows: true);
            page.List.HoldTaps(); // not the second click of the double click that opened it
            PadRow Fact(string label, string glyph, string detail) => new() { Label = L10n.Get(label), Glyph = glyph, Fact = true, Detail = detail };
            page.List.SetRows(new[]
            {
                Fact("RepairWhat", GlyphRepair, what),
                Fact("RepairScreen", "\uE7F4", L10n.Get("RepairScreenDetail")),
                Fact("RepairNoPicture", "\uE7E8", L10n.Get("RepairNoPictureDetail")),
                Fact("RepairAmdSoftware", "\uE713", L10n.Get("RepairAmdSoftwareDetail")),
                new PadRow { Label = L10n.Get("Cancel"), Glyph = "\uE711", Invoke = () => page.Back?.Invoke() },
                new PadRow { Label = L10n.Get("RepairNow"), Glyph = GlyphRepair, Detail = L10n.Get("RepairNowDetail"), Invoke = () =>
                {
                    page.Back?.Invoke();
                    // Checked again: a game, the charger or a download may have changed while the page was up.
                    if (RepairBlocked() is { } now) { Host.ShowToast(now); return; }
                    if (!DriverUpdates.Repair()) Host.ShowToast(L10n.Get("DriverBlockedBusy"));
                } },
            }, 4);
            Settings.OpenPage(page, title);
        }

        /// <summary>How a repair ended, for its row and the toast.</summary>
        internal static string RepairText(DriverScriptResult result, string? now, int? problem) => result switch
        {
            DriverScriptResult.Installed => now == null ? L10n.Get("RepairDone") : L10n.Format("RepairDone0", now),
            DriverScriptResult.InstalledNeedsRestart => L10n.Get("RepairDoneRestart"),
            DriverScriptResult.FinishesAtRestart => L10n.Get("RepairFinishesAtRestart"),
            DriverScriptResult.EarlierPutBack => L10n.Get("RepairEarlierPutBack"),
            DriverScriptResult.EarlierPutBackNeedsRestart => L10n.Get("RepairEarlierPutBackRestart"),
            DriverScriptResult.LeftBroken => problem is > 0 ? L10n.Format("RepairLeftBroken0", problem) : L10n.Get("RepairLeftBroken"),
            DriverScriptResult.NotUnpacked => L10n.Format("RepairNotUnpacked0", MakerName()),
            DriverScriptResult.NoRoom => L10n.Get("RepairNoRoom"),
            DriverScriptResult.NoCopy => L10n.Get("RepairNoCopy"),
            DriverScriptResult.SharedDriver => L10n.Get("RepairSharedDriver"),
            DriverScriptResult.NotRemoved => L10n.Get("RepairNotRemoved"),
            DriverScriptResult.HeldBack => L10n.Get("RepairHeldBack"),
            DriverScriptResult.Busy or DriverScriptResult.Declined or DriverScriptResult.DownloadFailed or DriverScriptResult.HashMismatch or DriverScriptResult.BadSignature or DriverScriptResult.WrongSigner => DriverResultText(result),
            _ => L10n.Get("RepairNotStarted"),
        };

        /// <summary>In the install running (waiting its turn or under way).</summary>
        private static bool Running(InstallState? state) =>
            state?.Step is InstallStep.Waiting or InstallStep.Downloading or InstallStep.Checking or InstallStep.Approve or InstallStep.Installing;

        private static bool Spinning(InstallState? state) =>
            state?.Step is InstallStep.Downloading or InstallStep.Checking or InstallStep.Approve or InstallStep.Installing;

        private static string? FailedText(InstallState? state) =>
            state is { Step: InstallStep.Failed, Result: { } result } ? DriverResultText(result, state.Now) : null;

        /// <summary>A blocked row shows its reason in place of the rest: what went wrong with the driver stays in front of it.</summary>
        private static string? Reason(string? wrong, string? blocked) =>
            blocked == null || wrong == null ? blocked : wrong.TrimEnd('.') + ". " + blocked;

        /// <summary>What an installed driver's device has now, while a restart is still due or once it is done.</summary>
        private static string? RunningText(InstallState? state, DriverOffer offer) => state switch
        {
            { Now: null } or null => null,
            { Step: InstallStep.NeedsRestart, Now: { } now } => L10n.Format(DriverChecks.RunsAlready(offer, now) ? "DriverNowRunningRestart0" : "DriverStillRunningUntilRestart0", now),
            { Step: InstallStep.Installed, Now: { } now } => L10n.Format("DriverNowRunning0", now),
            _ => null,
        };

        private static string MakerName() => L10n.Get(DriverUpdates.Maker == DriverSource.Lenovo ? "SourceLenovo" : "SourceAsus");

        /// <summary>When it was last checked, and that the maker's list didn't answer since.</summary>
        private static string? LastChecked()
        {
            string? last = DriverUpdates.CheckedAt is { } at ? L10n.Format("DriversLastChecked0", at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)) : null;
            if (DriverUpdates.MakerAnswered) return last;
            string silent = L10n.Format("MakerListDidntAnswer0", MakerName());
            return last == null ? silent : silent + " · " + last;
        }

        /// <summary>Why no newer graphics driver is offered, in full: what the maker lists and how old it is, or that it couldn't be asked.</summary>
        private static string GraphicsDetail()
        {
            string maker = MakerName();
            var listed = DriverUpdates.GraphicsListed;
            var made = DriverUpdates.Graphics?.Made;
            var news = DriverChecks.News(DriverUpdates.Graphics?.Version, listed, DriverUpdates.MakerAnswered);
            var parts = new List<string>
            {
                news switch
                {
                    GraphicsNews.MakersNewest when made is { } day && listed?.Released is { } posted =>
                        L10n.Format("GraphicsMakersNewestMade012", maker, day.ToString("Y", CultureInfo.CurrentCulture), PostedDay(posted)),
                    GraphicsNews.MakersNewest => L10n.Format("GraphicsMakersNewest0", maker),
                    GraphicsNews.NewerThanMakers => L10n.Format("GraphicsNewerThanMakers01", maker, DriverMatching.ShownVersion(listed!)),
                    GraphicsNews.MakerLists => L10n.Format("GraphicsMakerLists01", maker, DriverMatching.ShownVersion(listed!)),
                    GraphicsNews.MakerDidntAnswer => L10n.Format("GraphicsMakerDidntAnswer0", maker),
                    _ => L10n.Format("GraphicsNotListed0", maker),
                },
            };
            if (!DriverUpdates.WindowsUpdateAnswered) parts.Add(L10n.Get("WindowsUpdateDidntAnswer"));
            parts.Add(L10n.Get("AmdOwnDriversNotOffered"));
            return string.Join(" ", parts);
        }

        /// <summary>A row's value: <paramref name="idle"/> (Install, Put back) or the step its driver is at.</summary>
        private static string StepText(InstallState? state, string idle) => state?.Step switch
        {
            InstallStep.Waiting => L10n.Get("DriverStateWaiting"),
            InstallStep.Downloading => state.Fraction is double f ? L10n.Format("DriverStateDownloading0", (int)Math.Round(f * 100)) : L10n.Get("DriverStateDownloading"),
            InstallStep.Checking => L10n.Get("DriverStateChecking"),
            InstallStep.Approve => L10n.Get("DriverStateApprove"),
            InstallStep.Installing => L10n.Get("DriverStateInstalling"),
            InstallStep.Installed => L10n.Get("DriverStateInstalled"),
            InstallStep.NeedsRestart => L10n.Get("DriverStateRestart"),
            InstallStep.Failed => L10n.Get("DriverStateTryAgain"),
            _ => idle,
        };

        /// <summary>Why a driver didn't install (or wasn't put back), for its row and the toast.</summary>
        internal static string DriverResultText(DriverScriptResult result, string? now = null) => result switch
        {
            DriverScriptResult.Unchanged => now == null ? L10n.Get("DriverInstalledWithoutEffect") : L10n.Format("DriverUnchanged0", now),
            DriverScriptResult.EarlierPutBack => L10n.Get("DriverEarlierPutBack"),
            DriverScriptResult.EarlierPutBackNeedsRestart => L10n.Get("DriverEarlierPutBackRestart"),
            DriverScriptResult.LeftBroken => L10n.Get("DriverLeftBroken"),
            DriverScriptResult.Declined => L10n.Get("DriverDeclined"),
            DriverScriptResult.DownloadFailed => L10n.Get("DriverDownloadFailed"),
            DriverScriptResult.HashMismatch or DriverScriptResult.BadSignature or DriverScriptResult.WrongSigner => L10n.Get("DriverNotTrusted"),
            DriverScriptResult.NotOffered => L10n.Get("DriverNoLongerOffered"),
            DriverScriptResult.NoBackup => L10n.Get("KeptDriverMissing"),
            DriverScriptResult.Busy => L10n.Get("DriverBlockedBusy"),
            _ => L10n.Get("DriverInstallFailed"),
        };

        /// <summary>
        /// "32.0.23033.5002 → 32.0.32029.2010 · ASUS · 829 MB · posted 07/12/2026 · restart needed". A maker's date is the
        /// day it posted the driver, which can be long after it was made; Windows Update gives the driver's own.
        /// </summary>
        private static string OfferDetail(DriverOffer offer)
        {
            var p = offer.Package;
            var parts = new List<string> { offer.Device.Version is { } installed ? $"{installed} → {DriverMatching.ShownVersion(p)}" : DriverMatching.ShownVersion(p) };
            parts.Add(L10n.Get(p.Source switch { DriverSource.Asus => "SourceAsus", DriverSource.Lenovo => "SourceLenovo", _ => "SourceWindowsUpdate" }));
            if (p.Size is long size && size > 0) parts.Add(size >= 1 << 30 ? $"{size / (double)(1 << 30):0.0} GB" : $"{Math.Max(1, size >> 20)} MB");
            if (p.Released is { } released) parts.Add(p.Source == DriverSource.WindowsUpdate
                ? L10n.Format("DriverMade0", released.ToString("d", CultureInfo.CurrentCulture))
                : L10n.Format("DriverPosted0", PostedDay(released)));
            if (p.NeedsRestart) parts.Add(L10n.Get("RestartNeeded"));
            if (DriverUpdates.Fetching == offer.Key) parts.Add(L10n.Get("DriverFetching"));
            else if (DriverUpdates.Ready(offer)) parts.Add(L10n.Get("DriverReady"));
            return string.Join(" · ", parts);
        }

        /// <summary>ASUS gives a day only (midnight UTC), Lenovo a time.</summary>
        private static string PostedDay(DateTime posted) =>
            (posted.TimeOfDay == TimeSpan.Zero ? posted : posted.ToLocalTime()).ToString("d", CultureInfo.CurrentCulture);

        private static string? BlockText(DriverInstallBlock block) => block switch
        {
            DriverInstallBlock.GameRunning => L10n.Get("DriverBlockedGameRunning"),
            DriverInstallBlock.GameFrozen => L10n.Get("DriverBlockedQuickResume"),
            DriverInstallBlock.OnBattery => L10n.Get("DriverBlockedOnBattery"),
            DriverInstallBlock.BatteryLow => L10n.Format("DriverBlockedBatteryLow0", DriverMatching.MinBatteryPercent),
            DriverInstallBlock.Downloading => L10n.Get("DriverBlockedDownloading"),
            DriverInstallBlock.Busy => L10n.Get("DriverBlockedBusy"),
            _ => null,
        };
    }
}
