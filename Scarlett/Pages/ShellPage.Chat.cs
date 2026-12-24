using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Surfaces;
using Scarlett.Theming;
using System;
using System.Collections.Generic;

namespace Scarlett.Pages
{
    // Friends' messages in the shell: when they may be read (only while Scarlett is in front), the notice for a new one, how
    // many conversations are unread on the Friends tab's icon, and the controller while a message is typed on that page.
    public sealed partial class ShellPage
    {
        private ChatFeed _chatFeed = null!;

        /// <summary>The Friends tab's badges with how many conversations are unread: on the header's icon, and on the blade's in a theme with blades.</summary>
        private readonly List<(Border Badge, TextBlock Count)> _chatBadges = new();

        private void InitChat(ChatFeed feed)
        {
            _chatFeed = feed;
            Lifetime.On(() => feed.Changed += ShowChatBadge, () => feed.Changed -= ShowChatBadge, "ChatFeed.Changed (badge)");
            // The badge counts friends on the list only, so it follows the list too.
            feed.IsFriend = key => _friendsFeed.NameOf(key) != null;
            Lifetime.On(() => _friendsFeed.Changed += ShowChatBadge, () => _friendsFeed.Changed -= ShowChatBadge, "FriendsFeed.Changed (badge)");
            Lifetime.On(() => feed.NewMessage += OnChatMessage, () => feed.NewMessage -= OnChatMessage, "ChatFeed.NewMessage");
            // Live messages only while the page is really on screen, and let go before the device sleeps rather than up to 30 s later.
            Action covered = () => feed.SetCovered(_surfaces.Covered);
            Lifetime.On(() => _surfaces.CoverChanged += covered, () => _surfaces.CoverChanged -= covered, "SurfaceStack.CoverChanged (messages)");
            covered();
            Action rest = feed.RestChanged;
            Lifetime.On(() => Services.Sleep.SleepCoordinator.ActiveChanged += rest, () => Services.Sleep.SleepCoordinator.ActiveChanged -= rest, "SleepCoordinator.ActiveChanged (messages)");
            Action<bool> display = _ => DispatcherQueue.TryEnqueue(() => feed.RestChanged());
            Lifetime.On(() => OverlayService.DisplayChanged += display, () => OverlayService.DisplayChanged -= display, "OverlayService.DisplayChanged (messages)");
            // The page is going (a rebuild, or Scarlett closing): the next one says when it is in front.
            Lifetime.Defer(() => feed.SetInFront(false), "reading friends' messages");
        }

        /// <summary>
        /// "Marlowe: Want to play?" while Scarlett is in front, for a friend whose conversation isn't open. Outside the
        /// Friends page only: there the friend moves to New messages in view.
        /// </summary>
        private void OnChatMessage(ChatConversation conversation)
        {
            bool friendsShowing = ShowingTab.Id == ShellTabs.Friends && !_surfaces.Covered;
            if (friendsShowing || !MessagePopupRule.Announces(SettingsStore.Data.MessagePopups, LauncherIsActive, _chatFeed.OpenKey == conversation.Key)) return;
            string text = conversation.Last?.Text is { Length: > 0 } said ? ChatText.Preview(said) : L10n.Get("ChatNewMessage");
            string name = _friendsFeed.NameOf(conversation.Key) ?? conversation.Service.ToString(); // friends only (IsFriend)
            _notice.Show(L10n.Format("ChatToast", name, text), names: true);
        }

        /// <summary>The Friends tab's icon with its badge; every other tab's icon as it is.</summary>
        private FrameworkElement TabIconWithBadge(NavTab tab)
        {
            var icon = TabIcon(tab);
            if (tab.Surface.Id != ShellTabs.Friends) return icon;
            var count = new TextBlock
            {
                FontSize = TypeRamp.Caption, FontWeight = TypeRamp.Bold, Foreground = new SolidColorBrush(Palette.TextOnAccent),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false,
            };
            var badge = new Border
            {
                Child = count, MinWidth = 16, Height = 16, Padding = new Thickness(4, 0, 4, 1), CornerRadius = Theming.Shape.PillCorner(16), Background = Palette.AccentBrush,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -6, -9, 0), Visibility = Visibility.Collapsed,
            };
            _chatBadges.Add((badge, count));
            var both = new Grid();
            both.Children.Add(icon);
            both.Children.Add(badge);
            ShowChatBadge();
            return both;
        }

        private void ShowChatBadge()
        {
            int unread = _chatFeed.UnreadCount;
            foreach (var (badge, count) in _chatBadges)
            {
                badge.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (unread > 0) count.Text = unread > 9 ? "9+" : unread.ToString();
            }
        }

        /// <summary>
        /// While a message is typed on the showing tab, the touch keyboard has the controller: only B is Scarlett's, and
        /// ends the typing. With the keyboard closed, A brings it back, and Up, Down and B stop typing. LB and RB change
        /// tab as always, which ends it too.
        /// </summary>
        private bool TypingInput(PadButton button)
        {
            if (ShowingTab is not ITypingSurface { Typing: true } surface || button is PadButton.LB or PadButton.RB) return false;
            bool up = OnScreenKeyboard.Up(out _);
            switch (button)
            {
                case PadButton.B:
                    UiSound.Play(ElementSoundKind.GoBack);
                    surface.StopTyping("B");
                    break;
                case PadButton.A when !up:
                    OnScreenKeyboard.Show();
                    break;
                case PadButton.Up or PadButton.Down when !up:
                    surface.StopTyping(button.ToString());
                    break;
                default:
                    TypingPress(button);
                    break;
            }
            return true;
        }

        void IShellHost.TypingBegan()
        {
            // The focus taken back in the middle of it (OnTypingFocusLost) isn't a new start.
            if (_typing is { } t && t.Box.FocusState != FocusState.Unfocused) return;
            StartTyping();
        }

        void IShellHost.ShowFriendToast(string text, NoticeKind kind) => _notice.Show(text, kind, names: true);

        void IShellHost.TypingEnded(string why) => EndTyping(why);

        void IShellHost.OpenAccounts(FriendService? service) =>
            OpenSettingsAt(new SettingsView.Position(SettingsViewModel.AccountsId, service switch
            {
                FriendService.Steam => L10n.Get("SteamAccount"),
                FriendService.Epic => L10n.Get("EpicGamesAccount"),
                FriendService.Xbox => L10n.Get("XboxFriends"),
                _ => null,
            }, InCategory: true, new Dictionary<string, string>()));
    }
}
