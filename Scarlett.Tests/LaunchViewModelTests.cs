using Scarlett.Services;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LaunchViewModelTests
    {
        private sealed class Harness
        {
            public LaunchPromptInfo? Prompt;
            public bool WindowShown, WindowOffered, MouseControlsOffered;
            public readonly List<string> Pressed = new();
            public readonly LaunchViewModel Model;

            public Harness()
            {
                Model = new LaunchViewModel(() => Prompt, () => WindowShown, () => WindowOffered, () => MouseControlsOffered, id =>
                {
                    Pressed.Add(id);
                    return true;
                });
            }

            /// <summary>A prompt comes up, as the view relays it.</summary>
            public void Relay(LaunchPromptInfo prompt)
            {
                Prompt = prompt;
                Model.NewPrompt();
            }
        }

        private static LaunchPromptInfo Dialog(params string[] buttons) => new(true, "Steam", "Steam Guard", "Enter the code", buttons);

        private static LaunchPromptInfo LauncherWindow() => new(false, "EA app", "EA app", "", Array.Empty<string>());

        [Fact]
        public void TheContractIdsNeverChange()
        {
            // A theme's layout binds to these (phase 4): a renamed ID would break every theme that uses it.
            var model = new Harness().Model;
            Assert.Equal(new[] { "launch.progress", "launch.prompt", "launch.prompt.button", "launch.stage", "launch.window" },
                model.FeedIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal(
                new[] { "launch.cancel", "launch.mouse-controls", "launch.prompt.answer", "launch.prompt.next", "launch.prompt.previous", "launch.window.back",
                    "launch.window.show" },
                model.ActionIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal(new[] { "offered", "shown" }, new[] { LaunchViewModel.WindowOffered, LaunchViewModel.WindowShown });
        }

        [Fact]
        public void XTakesTheOfferOfMouseControlsOnlyWhileItIsOnScreen()
        {
            var h = new Harness();
            Assert.Null(h.Model.ActionFor(PadButton.X));
            Assert.False(h.Model.Run(LaunchViewModel.MouseControls));
            h.MouseControlsOffered = true;
            Assert.True(h.Model.Press(PadButton.X));
            Assert.Equal(new[] { LaunchViewModel.MouseControls }, h.Pressed);
            // A launcher's window above the loading screen has the controller.
            h.WindowShown = true;
            Assert.Null(h.Model.ActionFor(PadButton.X));
        }

        [Fact]
        public void ALaunchStartsALittleWayAlongAndNeverGoesBack()
        {
            var model = new Harness().Model;
            model.Start("Starting");
            Assert.Equal("Starting", model.Read(LaunchViewModel.StageFeed));
            Assert.Equal(LaunchViewModel.StartProgress, model.Read(LaunchViewModel.ProgressFeed));

            model.Advance("Waiting for Steam", 0.4);
            Assert.Equal("Waiting for Steam", model.Stage);
            Assert.Equal(0.4, model.Progress);

            // A stage that reports less keeps the bar where it was, but its text shows.
            model.Advance("Starting the game", 0.2);
            Assert.Equal("Starting the game", model.Stage);
            Assert.Equal(0.4, model.Progress);

            // The next launch starts over.
            model.Start("Starting");
            Assert.Equal(LaunchViewModel.StartProgress, model.Progress);
        }

        [Fact]
        public void WithNothingUpOnlyBDoesSomething()
        {
            var h = new Harness();
            foreach (var button in Enum.GetValues<PadButton>().Where(b => b != PadButton.B))
                Assert.Null(h.Model.ActionFor(button));
            Assert.Null(h.Model.Read(LaunchViewModel.PromptFeed));
            Assert.Null(h.Model.Read(LaunchViewModel.PromptButtonFeed));
            Assert.Null(h.Model.Read(LaunchViewModel.WindowFeed));
            Assert.Null(h.Model.FocusId);

            Assert.True(h.Model.Press(PadButton.B));
            Assert.Equal(new[] { LaunchViewModel.Cancel }, h.Pressed);
        }

        [Fact]
        public void ADialogsButtonsArePickedWithLeftAndRightAndStopAtTheEnds()
        {
            var h = new Harness();
            h.Relay(Dialog("Yes", "No", "Cancel"));
            Assert.Equal(0, h.Model.Read(LaunchViewModel.PromptButtonFeed));
            Assert.Null(h.Model.ActionFor(PadButton.Left));
            Assert.False(h.Model.Run(LaunchViewModel.PreviousButton));

            Assert.True(h.Model.Press(PadButton.Right));
            Assert.True(h.Model.Press(PadButton.Right));
            Assert.Equal(2, h.Model.PromptIndex);
            Assert.Equal("launch.prompt:2", h.Model.FocusId);
            Assert.Null(h.Model.ActionFor(PadButton.Right));
            Assert.False(h.Model.Run(LaunchViewModel.NextButton));
            Assert.Equal(2, h.Model.PromptIndex);

            Assert.True(h.Model.Press(PadButton.Left));
            Assert.Equal(1, h.Model.PromptIndex);
            Assert.Equal(new[] { LaunchViewModel.NextButton, LaunchViewModel.NextButton, LaunchViewModel.PreviousButton }, h.Pressed);
        }

        [Fact]
        public void ADialogIsAnsweredWithAOnTheButtonPicked()
        {
            var h = new Harness();
            h.Relay(Dialog("OK", "Cancel"));
            h.Model.Press(PadButton.Right);
            Assert.Equal(LaunchViewModel.Answer, h.Model.ActionFor(PadButton.A));
            Assert.True(h.Model.Press(PadButton.A));
            Assert.Equal(1, h.Model.PromptIndex);
            Assert.Equal(LaunchViewModel.Answer, h.Pressed[^1]);

            // A dialog doesn't offer a window to show, and B still cancels.
            Assert.Null(h.Model.ActionFor(PadButton.Y));
            Assert.Equal(LaunchViewModel.Cancel, h.Model.ActionFor(PadButton.B));
        }

        [Fact]
        public void ANewPromptStartsAtItsFirstButton()
        {
            var h = new Harness();
            h.Relay(Dialog("Retry", "Cancel"));
            h.Model.Press(PadButton.Right);
            Assert.Equal(1, h.Model.PromptIndex);

            h.Relay(Dialog("Allow", "Deny"));
            Assert.Equal(0, h.Model.PromptIndex);
            Assert.Equal(0, h.Model.Read(LaunchViewModel.PromptButtonFeed));
            Assert.Same(h.Prompt, h.Model.Read(LaunchViewModel.PromptFeed));
        }

        [Fact]
        public void ALaunchersWindowOnTheLoadingScreenIsShownWithAOrY()
        {
            // A launcher's window that looks like an error or a question: the card says so, and A (or Y) shows it.
            var h = new Harness { WindowOffered = true };
            h.Relay(LauncherWindow());
            Assert.Equal(LaunchViewModel.ShowWindow, h.Model.ActionFor(PadButton.A));
            Assert.Equal(LaunchViewModel.ShowWindow, h.Model.ActionFor(PadButton.Y));
            Assert.Null(h.Model.ActionFor(PadButton.Right));
            Assert.Equal(LaunchViewModel.WindowOffered, h.Model.Read(LaunchViewModel.WindowFeed));
            Assert.False(h.Model.Run(LaunchViewModel.Answer));

            Assert.True(h.Model.Press(PadButton.A));
            Assert.Equal(new[] { LaunchViewModel.ShowWindow }, h.Pressed);
        }

        [Fact]
        public void YShowsAnOfferedWindowWithoutACard()
        {
            // A launcher's own window that has been up a while: only the hint under the stage offers it.
            var h = new Harness { WindowOffered = true };
            Assert.Null(h.Model.ActionFor(PadButton.A));
            Assert.True(h.Model.Press(PadButton.Y));
            Assert.Equal(new[] { LaunchViewModel.ShowWindow }, h.Pressed);

            h.WindowOffered = false;
            Assert.Null(h.Model.ActionFor(PadButton.Y));
            Assert.False(h.Model.Run(LaunchViewModel.ShowWindow));
        }

        [Fact]
        public void WhileAWindowIsShownOnlyYIsTheLoadingScreens()
        {
            // The window above the loading screen has the controller: Y comes back, everything else is left to it.
            var h = new Harness { WindowShown = true, WindowOffered = true };
            h.Relay(Dialog("OK", "Cancel"));
            foreach (var button in Enum.GetValues<PadButton>().Where(b => b != PadButton.Y))
                Assert.Null(h.Model.ActionFor(button));
            Assert.Equal(LaunchViewModel.WindowShown, h.Model.Read(LaunchViewModel.WindowFeed));

            Assert.True(h.Model.Press(PadButton.Y));
            Assert.Equal(new[] { LaunchViewModel.BackToLoading }, h.Pressed);

            h.WindowShown = false;
            Assert.False(h.Model.Run(LaunchViewModel.BackToLoading));
        }

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>The feeds announced while <paramref name="change"/> runs, in order.</summary>
        private static List<string> Announced(LaunchViewModel model, Action change)
        {
            var told = new List<string>();
            model.FeedChanged += told.Add;
            change();
            model.FeedChanged -= told.Add;
            return told;
        }

        [Fact]
        public void TheStagesAreAnnouncedOnlyWhenTheyChange()
        {
            var h = new Harness();
            Assert.Equal(new[] { LaunchViewModel.StageFeed, LaunchViewModel.ProgressFeed }, Announced(h.Model, () => h.Model.Start("Starting")));
            Assert.Equal(new[] { LaunchViewModel.StageFeed }, Announced(h.Model, () => h.Model.Advance("Waiting for Steam", 0.01)));
            Assert.Equal(new[] { LaunchViewModel.ProgressFeed }, Announced(h.Model, () => h.Model.Advance("Waiting for Steam", 0.5)));
            Assert.Empty(Announced(h.Model, () => h.Model.Advance("Waiting for Steam", 0.5)));
        }

        [Fact]
        public void APromptItsButtonsAndTheWindowAreAnnounced()
        {
            var h = new Harness();
            // The view brackets what it changes itself.
            Assert.Equal(new[] { LaunchViewModel.PromptFeed, LaunchViewModel.PromptButtonFeed }, Announced(h.Model, () =>
            {
                var before = h.Model.Note();
                h.Relay(Dialog("OK", "Cancel"));
                h.Model.Tell(before);
            }));
            // The same prompt described afresh isn't a change.
            Assert.Empty(Announced(h.Model, () =>
            {
                var before = h.Model.Note();
                h.Prompt = Dialog("OK", "Cancel");
                h.Model.Tell(before);
            }));
            Assert.Equal(new[] { LaunchViewModel.PromptButtonFeed }, Announced(h.Model, () => h.Model.Run(LaunchViewModel.NextButton)));
            Assert.Empty(Announced(h.Model, () => h.Model.Run(LaunchViewModel.NextButton)));
            // An action whose press shows a launcher's window: announced once the action is done.
            Assert.Equal(new[] { LaunchViewModel.WindowFeed }, Announced(h.Model, () =>
            {
                var before = h.Model.Note();
                h.WindowOffered = true;
                h.Model.Tell(before);
            }));
            Assert.Equal(new[] { LaunchViewModel.WindowFeed }, Announced(h.Model, () =>
            {
                var before = h.Model.Note();
                h.WindowShown = true;
                h.Model.Tell(before);
            }));
        }

        [Fact]
        public void NothingIsNotedWithoutAListener()
        {
            var h = new Harness();
            Assert.Null(h.Model.Note());
            h.Model.Tell(null);
            h.Model.Start("Starting");
            Assert.Equal(new[] { LaunchViewModel.StageFeed }, Announced(h.Model, () => h.Model.Advance("Signing in", 0)));
        }
    }
}
