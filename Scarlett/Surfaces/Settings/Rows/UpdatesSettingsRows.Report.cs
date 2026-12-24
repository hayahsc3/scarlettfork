using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Reports;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;

namespace Scarlett.Surfaces
{
    // Report a problem (Settings → Updates and about → Troubleshooting): the player picks what went wrong, may add a line
    // with the keyboard, sees the whole report as it will go (the facts and the end of the log, scrubbed), and sends it to
    // the team's private Discord channel through the upload service (ReportSender). The answer is a short ID to quote on
    // Discord; a report that couldn't go can be copied instead. One a minute and ten a day (ReportLimit).
    internal sealed partial class UpdatesSettingsRows
    {
        private static readonly HttpClient ReportHttp = CreateReportClient();

        /// <summary>The categories in the order the first page lists them, with their glyphs and strings.</summary>
        private static readonly (ProblemCategory Category, string Glyph, string Key)[] ReportCategories =
        [
            (ProblemCategory.Crash, "", "ReportCategoryCrash"),
            (ProblemCategory.Controls, "", "ReportCategoryControls"),
            (ProblemCategory.Power, "", "ReportCategoryPower"),
            (ProblemCategory.Library, "", "ReportCategoryLibrary"),
            (ProblemCategory.Display, "", "ReportCategoryDisplay"),
            (ProblemCategory.Other, "", "ReportCategoryOther"),
        ];

        /// <summary>The report being put together: what it is about, the player's line, and the report as built from them.</summary>
        private sealed class ReportDraft
        {
            public required ProblemCategory Category { get; init; }
            public required ReportFacts Facts { get; init; }
            public required IReadOnlyList<string> Log { get; init; }
            public required ReportScrubber Scrubber { get; init; }
            public string? Line { get; set; }
            public ProblemReport? Report { get; set; }
            /// <summary>The report drawn in the preview pane, kept so moving between rows doesn't draw it again.</summary>
            public FrameworkElement? Drawn { get; set; }
            public ProblemReport? DrawnFor { get; set; }
            public bool Sending { get; set; }
            /// <summary>The report being built again with a new line: Send waits for it, so what goes is what shows.</summary>
            public Task Rebuilt { get; set; } = Task.CompletedTask;
            /// <summary>On its way or sent: a line added now wouldn't be in it.</summary>
            public bool LineClosed => Sending || SentId != null;
            /// <summary>The report's ID once it went, for a page still open under the one the player was on then.</summary>
            public string? SentId { get; set; }
            public PadPanel? CategoryPage { get; set; }
        }

        private PadRow ReportRow() =>
            new()
            {
                Label = L10n.Get("ReportAProblem"), Glyph = "", OpensPage = true, Detail = L10n.Get("ReportAProblemDescription"),
                Invoke = OpenReportCategories,
            };

        /// <summary>The first page: what went wrong.</summary>
        private void OpenReportCategories()
        {
            var panel = new PadPanel(PanelSide.Full, L10n.Get("ReportAProblem"), L10n.Get("ReportWhatWentWrong"), settingsRows: true);
            panel.List.SetRows(ReportCategories.Select(c => new PadRow
            {
                Label = L10n.Get(c.Key), Glyph = c.Glyph, Detail = L10n.Get(c.Key + "Description"), OpensPage = true,
                Invoke = () => _ = StartReportAsync(c.Category, panel),
            }).ToArray());
            Settings.OpenPage(panel, L10n.Get("ReportAProblem"), L10n.Get("ReportWhatWentWrong"));
        }

        /// <summary>Reads the facts and the log, builds the report off the UI thread, then shows it.</summary>
        private async Task StartReportAsync(ProblemCategory category, PadPanel categories)
        {
            try
            {
                var facts = ReportFactsReader.Read();
                var scrubber = new ReportScrubber(ReportFactsReader.PersonalWords());
                var draft = await Task.Run(() =>
                {
                    string[] log;
                    try { log = DebugLogger.TailLines(ProblemReport.MaxLogLines); }
                    catch (IOException ex)
                    {
                        DebugLogger.Log($"[Report] the log couldn't be read: {ex.GetType().Name}");
                        log = [];
                    }
                    var d = new ReportDraft { Category = category, Facts = facts, Log = log, Scrubber = scrubber, CategoryPage = categories };
                    d.Report = ProblemReport.Build(category, null, facts, log, scrubber, DateTime.UtcNow);
                    return d;
                });
                // Left meanwhile, or a second press while the first one's preview came up: not another one.
                if (Settings.Active?.ActivePage == categories) OpenReportPreview(draft);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Report] couldn't be made: {ex.GetType().Name}");
                Host.ShowToast(L10n.Get("ReportCouldNotBeMade"), NoticeKind.Error);
            }
        }

        /// <summary>The second page: the report as it will go, the line to add, Send and Copy.</summary>
        private void OpenReportPreview(ReportDraft draft)
        {
            var panel = new PadPanel(PanelSide.Full, L10n.Get("ReportAProblem"), L10n.Get("ReportCheckTitle"), settingsRows: true);
            UIElement Drawn() => DrawnReport(draft);
            string CategoryName() => L10n.Get(ReportCategories.First(c => c.Category == draft.Category).Key);
            panel.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("ReportSend"), Glyph = "", Detail = L10n.Get("ReportSendDescription"),
                    Value = () => draft.Sending ? L10n.Get("ReportSending") : "", Busy = () => draft.Sending,
                    Preview = Drawn, Invoke = () => _ = SendReportAsync(draft, panel) },
                new PadRow { Label = L10n.Get("ReportAddLine"), Glyph = "", Detail = L10n.Get("ReportAddLineDescription"),
                    Value = () => string.IsNullOrEmpty(draft.Report?.Line) ? L10n.Get("ReportOptional") : draft.Report!.Line,
                    Dimmed = () => draft.LineClosed, Preview = Drawn, Invoke = () => EditReportLine(draft, panel) },
                new PadRow { Label = L10n.Get("ReportCopy"), Glyph = "", Detail = L10n.Get("ReportCopyDescription"),
                    Preview = Drawn, Invoke = () => CopyReport(draft) },
                new PadRow { Label = L10n.Get("ReportProblemKind"), Glyph = "", Detail = L10n.Get("ReportProblemKindDescription"),
                    Value = CategoryName, Preview = Drawn, Invoke = () => panel.Back?.Invoke() },
            });
            panel.ExtraInput = button => button is PadButton.LT or PadButton.RT && ScrollReport(draft, button == PadButton.RT);
            panel.SettingsHints = [("A", L10n.Get("Select")), ("LT / RT", L10n.Get("ReportScroll")), ("B", L10n.Get("Back"))];
            Settings.OpenPage(panel, L10n.Get("ReportCheckTitle"), L10n.Get("ReportSendDescription"));
        }

        /// <summary>The player's line, typed with the keyboard; the report is built again with it.</summary>
        private void EditReportLine(ReportDraft draft, PadPanel preview)
        {
            if (draft.LineClosed) return;
            _textEntry.Edit(L10n.Get("ReportAddLine"), L10n.Get("ReportLineHint"), draft.Line, line => draft.Rebuilt = RebuildReportAsync(draft, preview, line));
        }

        private static async Task RebuildReportAsync(ReportDraft draft, PadPanel preview, string? line)
        {
            draft.Line = line;
            try
            {
                draft.Report = await Task.Run(() =>
                    ProblemReport.Build(draft.Category, line, draft.Facts, draft.Log, draft.Scrubber, DateTime.UtcNow));
            }
            catch (Exception ex) { DebugLogger.Log($"[Report] couldn't be made again: {ex.GetType().Name}"); }
            preview.List.RefreshValues();
        }

        /// <summary>
        /// The report as it goes, for the preview pane: what is sent with it first, then the text, in small type. Drawn once
        /// per version of the report; the pane's own scroller moves through it (touch, or LT / RT).
        /// </summary>
        private static FrameworkElement DrawnReport(ReportDraft draft)
        {
            var report = draft.Report!;
            if (draft.Drawn != null && draft.DrawnFor == report) return draft.Drawn;
            var stack = new StackPanel { Spacing = 0 };
            stack.Children.Add(new TextBlock
            {
                Text = L10n.Format("ReportWhatIsSent", report.LogLines),
                FontSize = TypeRamp.BodySmall, Opacity = 0.75, TextWrapping = TextWrapping.WrapWholeWords,
                Foreground = new SolidColorBrush(Palette.Text), Margin = new Thickness(0, 0, 0, 12),
            });
            var mono = new FontFamily("Cascadia Mono, Consolas");
            var brush = new SolidColorBrush(Palette.Text);
            // A block for every hundred lines: one text block with the whole log would be measured as one piece.
            var lines = report.Text.TrimEnd('\n').Split('\n');
            for (int i = 0; i < lines.Length; i += 100)
                stack.Children.Add(new TextBlock
                {
                    Text = string.Join('\n', lines.Skip(i).Take(100)),
                    FontFamily = mono, FontSize = TypeRamp.Caption, TextWrapping = TextWrapping.Wrap, Foreground = brush,
                    IsTextSelectionEnabled = false,
                });
            draft.Drawn = stack;
            draft.DrawnFor = report;
            return stack;
        }

        /// <summary>LT / RT: the preview pane's scroller moves the report a screen up or down.</summary>
        private static bool ScrollReport(ReportDraft draft, bool down)
        {
            DependencyObject? at = draft.Drawn;
            while (at != null && at is not ScrollViewer) at = VisualTreeHelper.GetParent(at);
            if (at is not ScrollViewer scroller) return true;
            double step = Math.Max(120, scroller.ViewportHeight * 0.8);
            scroller.ChangeView(null, Math.Clamp(scroller.VerticalOffset + (down ? step : -step), 0, scroller.ScrollableHeight), null);
            return true;
        }

        private void CopyReport(ReportDraft draft)
        {
            if (draft.Report == null) return;
            var data = new DataPackage();
            data.SetText(draft.Report.Text.Replace("\n", Environment.NewLine));
            Clipboard.SetContent(data);
            Host.ShowToast(L10n.Get("ReportCopied"));
        }

        /// <summary>Send: within the limits, to the upload service; then the ID, or why it didn't go.</summary>
        private async Task SendReportAsync(ReportDraft draft, PadPanel preview)
        {
            if (draft.Sending || draft.Report == null) return;
            if (draft.SentId is string sentId) { OpenReportSent(draft, preview, sentId); return; } // not a second time
            if (!draft.Rebuilt.IsCompleted)
            {
                draft.Sending = true; // a second press meanwhile doesn't send it twice
                await draft.Rebuilt;
                draft.Sending = false;
            }
#if DEBUG
            if (DevPreview.ReportAnswer is { } fake)
            {
                var stand = fake.StartsWith("SR-", StringComparison.Ordinal) ? new ReportAnswer(fake, ReportRefusal.None)
                    : new ReportAnswer(null, Enum.TryParse<ReportRefusal>(fake, ignoreCase: true, out var why) ? why : ReportRefusal.Unreachable);
                if (stand.Sent) OpenReportSent(draft, preview, stand.Id!);
                else OpenReportNotSent(draft, preview, stand.Refusal);
                return;
            }
#endif
            var d = SettingsStore.Data;
            var (wait, _) = ReportLimit.Check(d.ProblemReportsSent, DateTime.UtcNow);
            if (wait != ReportWait.None)
            {
                DebugLogger.Log($"[Report] held back by this install's limit: {wait}");
                OpenReportNotSent(draft, preview, wait == ReportWait.Minute ? ReportRefusal.Minute : ReportRefusal.Day);
                return;
            }
            d.ProblemReportKey ??= NewReportKey();
            SettingsStore.Save();

            draft.Sending = true;
            preview.List.RefreshValues();
            ReportAnswer answer;
            try
            {
                string json = draft.Report.ToJson(d.ProblemReportKey);
                answer = await ReportSender.SendAsync(ReportHttp, ReportSender.Service, json, CancellationToken.None);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Report] send failed: {ex.GetType().Name}");
                answer = new(null, ReportRefusal.Unreachable);
            }
            draft.Sending = false;
            preview.List.RefreshValues();

            // Left while it was going: the answer is said where the player is now, not opened as a page over it.
            bool left = Settings.Active?.ActivePage != preview;
            if (answer.Sent)
            {
                d.ProblemReportsSent = ReportLimit.Record(d.ProblemReportsSent, DateTime.UtcNow);
                SettingsStore.Save();
                DebugLogger.Log($"[Report] sent as {answer.Id} ({ProblemReport.WireId(draft.Category)}, {draft.Report.LogLines} log lines)");
                draft.SentId = answer.Id;
                if (left) Host.ShowToast($"{L10n.Get("ReportSentTitle")}  ·  {answer.Id}");
                else OpenReportSent(draft, preview, answer.Id!);
            }
            else
            {
                DebugLogger.Log($"[Report] not sent: {answer.Refusal}");
                if (left) Host.ShowToast(L10n.Get("ReportNotSentTitle"), NoticeKind.Error);
                else OpenReportNotSent(draft, preview, answer.Refusal);
            }
        }

        /// <summary>The last page after a send: the report's ID, to quote on Discord.</summary>
        private void OpenReportSent(ReportDraft draft, PadPanel preview, string id)
        {
            var panel = new PadPanel(PanelSide.Full, L10n.Get("ReportAProblem"), L10n.Get("ReportSentTitle"), settingsRows: true);
            // The sentence sits once, on the page; the rows' pane shows only the ID.
            UIElement Id() => ReportIdBlock(id, withBody: false);
            panel.Extra = ReportIdBlock(id, withBody: true);
            panel.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("ReportDone"), Glyph = "", Preview = Id,
                    Invoke = () => panel.Back?.Invoke() },
                new PadRow { Label = L10n.Get("ReportCopyId"), Glyph = "", Preview = Id,
                    Invoke = () =>
                    {
                        var data = new DataPackage();
                        data.SetText(id);
                        Clipboard.SetContent(data);
                        Host.ShowToast(L10n.Get("ReportIdCopied"));
                    } },
                new PadRow { Label = L10n.Get("ScarlettOnDiscord"), Glyph = "", Detail = L10n.Get("ScarlettOnDiscordDescription"), Preview = Id,
                    Invoke = () => Host.OpenUri(UpdateCheck.DiscordInvite) },
            });
            Settings.OpenPage(panel, L10n.Get("ReportSentTitle"), L10n.Get("ReportSentBody"));
            // B (and Done) leave the report altogether, back to Updates and about: the report is sent, and going back to it
            // would offer to send it again. Each page's own Back, the newest first.
            var back = panel.Back;
            panel.Back = () =>
            {
                back?.Invoke();
                preview.Back?.Invoke();
                draft.CategoryPage?.Back?.Invoke();
            };
        }

        /// <summary>The page after a report that didn't go: why, in plain words, and the report to copy instead.</summary>
        private void OpenReportNotSent(ReportDraft draft, PadPanel preview, ReportRefusal why)
        {
            string reason = L10n.Get(why switch
            {
                ReportRefusal.Minute => "ReportNotSentMinute",
                ReportRefusal.Day => "ReportNotSentDay",
                ReportRefusal.Full => "ReportNotSentFull",
                ReportRefusal.Refused => "ReportNotSentRefused",
                _ => "ReportNotSentUnreachable",
            });
            var panel = new PadPanel(PanelSide.Full, L10n.Get("ReportAProblem"), L10n.Get("ReportNotSentTitle"), settingsRows: true);
            panel.Extra = new TextBlock
            {
                Text = $"{reason} {L10n.Get("ReportNotSentCopyOffer")}", FontSize = TypeRamp.BodyLarge, TextWrapping = TextWrapping.WrapWholeWords,
                Foreground = new SolidColorBrush(Palette.Text), Margin = new Thickness(0, 0, 0, 16),
            };
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("ReportCopy"), Glyph = "", Detail = L10n.Get("ReportNotSentCopyOffer"),
                    Invoke = () => CopyReport(draft) },
                new() { Label = L10n.Get("ScarlettOnDiscord"), Glyph = "", Detail = L10n.Get("ScarlettOnDiscordDescription"),
                    Invoke = () => Host.OpenUri(UpdateCheck.DiscordInvite) },
            };
            // Only where trying again can help: a refused report or one held by a limit would be refused again.
            if (why == ReportRefusal.Unreachable)
                rows.Insert(1, new() { Label = L10n.Get("ReportTryAgain"), Glyph = "", Detail = reason,
                    Invoke = () => { panel.Back?.Invoke(); _ = SendReportAsync(draft, preview); } });
            rows.Add(new() { Label = L10n.Get("Back"), Glyph = "", Invoke = () => panel.Back?.Invoke() });
            panel.List.SetRows(rows);
            Settings.OpenPage(panel, L10n.Get("ReportNotSentTitle"), reason);
        }

        /// <summary>The report's ID, large, with or without the sentence that goes with it.</summary>
        private static FrameworkElement ReportIdBlock(string id, bool withBody)
        {
            var block = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 16) };
            if (withBody)
                block.Children.Add(new TextBlock { Text = L10n.Get("ReportSentBody"), FontSize = TypeRamp.Body, Opacity = 0.8, TextWrapping = TextWrapping.WrapWholeWords, Foreground = new SolidColorBrush(Palette.Text) });
            block.Children.Add(new TextBlock { Text = id, FontSize = TypeRamp.Hero, FontWeight = TypeRamp.Bold, Foreground = new SolidColorBrush(Palette.Accent), IsTextSelectionEnabled = false });
            return block;
        }

        private static string NewReportKey() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

        private static HttpClient CreateReportClient()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Scarlett", "1.0"));
            return http;
        }
    }
}
