using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using VirtualKey = Windows.System.VirtualKey;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// A conversation with one friend, under their banner on the Friends page: the view for <see cref="ChatViewModel"/>.
    /// While friends are browsed it only shows the last messages, its replies dimmed; <see cref="Enter"/> (X on the friend)
    /// gives it the controller. The newest message is at the bottom; Up and Down scroll, Up at the top reads older ones.
    /// Left and Right move along the quick replies, the message box and Send; A sends or starts typing, Y types, B goes
    /// back to the friends. While typing, Enter sends and B stops typing (the text stays).
    /// </summary>
    internal sealed class ChatView
    {
        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);
        private const double ScrollStep = 140, BubbleWidth = 420, ChipHeight = 34, BoxHeight = 42, BrowsingOpacity = 0.55;
        /// <summary>Messages closer together than this from the same person share one time line.</summary>
        private static readonly TimeSpan RunGap = TimeSpan.FromMinutes(5);

        private readonly IShellHost _host;
        private readonly ChatFeed _feed;
        private readonly ChatViewModel _model;
        private readonly Action<bool> _enter;

        private readonly Grid _root = new();
        private readonly StackPanel _lines = new() { Spacing = 4, Padding = new Thickness(20, 12, 20, 6), VerticalAlignment = VerticalAlignment.Bottom };
        private readonly ScrollViewer _scroll;
        private readonly TextBlock _note;
        private readonly StackPanel _bottom = new() { Spacing = 10, Padding = new Thickness(20, 8, 20, 18) };
        private readonly ScrollViewer? _repliesScroll;
        private readonly List<Border> _replyChips = new();
        private readonly TextBox? _box;
        private readonly Border? _boxFrame, _sendChip;
        private readonly FrameworkElement? _typeGlyph;
        /// <summary>While the service refused: what happened, over the messages, and Try again in the replies' place.</summary>
        private readonly Border _stopNote;
        private readonly TextBlock _stopTitle, _stopBody;
        private readonly StackPanel _stopRow = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
        private readonly List<Border> _stopChips = new();
        private DispatcherQueueTimer? _typingEnds;
        /// <summary>Services say again every few seconds that a friend is typing, and nothing when they stop.</summary>
        private static readonly TimeSpan TypingLasts = TimeSpan.FromSeconds(11);

        private string? _linesKey, _firstLineId;
        private bool _loadingOlder, _asked, _active, _compact;
        private int _shownFocus;
        /// <summary>Where to put the scroll once the lines are laid out: at the end, or as far from the end as before.</summary>
        private (bool ToEnd, double FromBottom)? _pendingScroll;

        /// <param name="enter">The conversation was touched while friends are browsed: give it the controller. True: the touch was in the message box, which keeps the focus.</param>
        /// <param name="closed">B: back to the friends.</param>
        public ChatView(IShellHost host, ChatFeed feed, Person friend, IChatService service, Action<bool> enter, Action closed)
        {
            _host = host;
            _feed = feed;
            Friend = friend;
            Account = service.Me;
            _enter = enter;
            var quick = new[] { L10n.Get("ChatQuickWantToPlay"), L10n.Get("ChatQuickFiveMinutes"), L10n.Get("ChatQuickGG"), L10n.Get("ChatQuickOnMyWay") };
            _model = new ChatViewModel(friend, () => service.Me, quick, continuation => feed.ReadAsync(friend, continuation, Account),
                text => feed.SendAsync(friend, text, Account), closed, BeginTyping, retry: () => feed.TryAgain(friend.Service),
                maxLength: service.Can.Send ? service.Can.MaxLength : ChatText.MaxLength, rewrites: service.Can.Rewrites, sentId: () => feed.LastSentId(friend), follow: true);
            _model.NewestRead += () => { if (_active) MarkSeen(); };
            // The player may have gone on to another friend, or another tab: a message that didn't go must not go unnoticed.
            _model.NotSent += () => { if (!_active) host.ShowFriendToast(L10n.Format("ChatNotSentTo0", friend.Name), NoticeKind.Error); };
            _model.NotListed += state =>
            {
                bool taken = state == ChatLineState.Unlisted;
                DebugLogger.Log($"[Chat] {friend.ServiceName}: the conversation doesn't list a message sent from here, shown as {(taken ? "not confirmed" : "not sent")}");
                if (taken && !_active) host.ShowFriendToast(L10n.Format("ChatNotConfirmedTo0", friend.Name), NoticeKind.Error);
            };

            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _root.RowDefinitions.Add(new RowDefinition());
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _scroll = new ScrollViewer
            {
                Content = _lines, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Enabled,
                HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            _lines.SizeChanged += (_, _) => ApplyPendingScroll();
            // Less room (the banner coming back, the keyboard): the newest message stays in view.
            _scroll.SizeChanged += (_, e) =>
            {
                if (_scroll.ScrollableHeight > 0 && _scroll.ScrollableHeight - _scroll.VerticalOffset <= Math.Max(40, e.PreviousSize.Height - e.NewSize.Height + 40)) ToEnd();
            };
            // The wheel at the top brings the older messages in, as Up does.
            _scroll.AddHandler(UIElement.PointerWheelChangedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
            {
                if (e.GetCurrentPoint(_scroll).Properties.MouseWheelDelta > 0 && _scroll.VerticalOffset <= 1) LoadOlder();
            }), handledEventsToo: true);
            Grid.SetRow(_scroll, 1);
            _root.Children.Add(_scroll);
            _note = new TextBlock
            {
                FontSize = TypeRamp.Body, Foreground = new SolidColorBrush(Palette.TextSecondary), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(32, 12, 32, 12),
            };
            Grid.SetRow(_note, 1);
            _root.Children.Add(_note);
            Grid.SetRow(_bottom, 2);
            _root.Children.Add(_bottom);

            _stopTitle = new TextBlock { FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, TextWrapping = TextWrapping.Wrap };
            var said = new StackPanel { Spacing = 2 };
            said.Children.Add(_stopTitle);
            said.Children.Add(_stopBody = new TextBlock { FontSize = TypeRamp.BodySmall, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Palette.TextSecondary) });
            var stop = new Grid { ColumnSpacing = 12 };
            stop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            stop.ColumnDefinitions.Add(new ColumnDefinition());
            stop.Children.Add(new FontIcon { Glyph = "\uE7BA", FontSize = TypeRamp.Title, Foreground = new SolidColorBrush(Palette.DangerText), VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(said, 1);
            stop.Children.Add(said);
            _stopNote = new Border { Child = stop, Padding = new Thickness(20, 10, 20, 10), Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)), Visibility = Visibility.Collapsed };
            _root.Children.Add(_stopNote);
            StopChip(L10n.Get("TryAgain"));
            _bottom.Children.Add(_stopRow);

            var replies = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            for (int i = 0; i < quick.Length; i++)
            {
                int index = i;
                var chip = Chip(Label(quick[i], TypeRamp.Regular), ChipHeight);
                // The first touch gives the conversation the controller; it doesn't also send.
                chip.Tapped += (_, _) =>
                {
                    bool was = _active;
                    _enter(false);
                    _model.Run(ChatViewModel.FocusAt, index);
                    if (was) _model.Run(ChatViewModel.Press);
                    RefreshFocus();
                };
                _replyChips.Add(chip);
                replies.Children.Add(chip);
            }
            _repliesScroll = new ScrollViewer
            {
                Content = replies, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Enabled,
                VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            _bottom.Children.Add(_repliesScroll);

            string placeholder = L10n.Format("ChatMessage0", friend.Name);
            _box = new TextBox
            {
                MaxLength = service.Can.MaxLength, PlaceholderText = placeholder, AcceptsReturn = false, TextWrapping = TextWrapping.NoWrap,
                FontSize = TypeRamp.Body, VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
            };
            SearchBoxChrome.Apply(_box); // the frame around it is the box
            // These are words, unlike the names searched for.
            _box.IsSpellCheckEnabled = _box.IsTextPredictionEnabled = true;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_box, placeholder);
            _box.TextChanged += (_, _) => { if (_model.Run(ChatViewModel.SetDraft, _box.Text)) RefreshRow(); };
            _box.KeyDown += OnBoxKey;
            _box.GotFocus += (_, _) =>
            {
                _enter(true);
                _model.Run(ChatViewModel.FocusAt, _model.TypeIndex);
                _host.TypingBegan();
                TypingChanged?.Invoke();
                RefreshFocus();
            };
            _box.LostFocus += (_, _) => { TypingChanged?.Invoke(); RefreshFocus(); };
            var content = new Grid { ColumnSpacing = 8, Padding = new Thickness(10, 0, 10, 0) };
            content.ColumnDefinitions.Add(new ColumnDefinition());
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.Children.Add(_box);
            _typeGlyph = PadPanel.Glyph("Y");
            _typeGlyph.Margin = new Thickness(0, 0, 4, 0);
            Grid.SetColumn(_typeGlyph, 1);
            content.Children.Add(_typeGlyph);
            _boxFrame = Chip(content, BoxHeight);
            _boxFrame.Padding = new Thickness(0);
            _boxFrame.HorizontalAlignment = HorizontalAlignment.Stretch;

            var send = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            send.Children.Add(new FontIcon { Glyph = "\uE724", FontSize = TypeRamp.Body, VerticalAlignment = VerticalAlignment.Center });
            send.Children.Add(Label(L10n.Get("ChatSend"), TypeRamp.SemiBold));
            _sendChip = Chip(send, BoxHeight);
            _sendChip.Visibility = Visibility.Collapsed;
            _sendChip.Tapped += (_, _) => { _enter(false); _model.Run(ChatViewModel.Send); RefreshFocus(); };

            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(_boxFrame);
            Grid.SetColumn(_sendChip, 1);
            row.Children.Add(_sendChip);
            _bottom.Children.Add(row);
            _bottom.Opacity = BrowsingOpacity;
            _model.Changed += OnChanged;
        }

        private void StopChip(string label)
        {
            int index = _stopChips.Count;
            var chip = Chip(Label(label, TypeRamp.SemiBold), BoxHeight);
            chip.Tapped += (_, _) => { _enter(false); _model.Run(ChatViewModel.FocusAt, index); _model.Run(ChatViewModel.Press); };
            _stopChips.Add(chip);
            _stopRow.Children.Add(chip);
        }

        /// <summary>Whether the service refused, as the feed knows it now. Asked again, the conversation is read again.</summary>
        public void ShowStop()
        {
            var stop = _feed.StopOf(Friend.Service);
            var before = _model.Stopped;
            // Something was open over the page meanwhile: what came is seen only now.
            if (_active && _asked) MarkSeen();
            if (stop == before) return;
            if (stop != ChatStop.None) StopTyping("the service refused");
            _model.SetStopped(stop);
            if (stop == ChatStop.None && (_asked || _active)) Ask();
        }

        /// <summary>Something came over the live connection for this friend.</summary>
        public void Arrived(ChatEvent e)
        {
            switch (e.Kind)
            {
                case ChatEventKind.Message when e.Message is { } message: _model.Take(message); break;
                case ChatEventKind.Deleted when e.MessageId is { } id: _model.Remove(id); break;
                case ChatEventKind.Typing:
                    if (_typingEnds == null)
                    {
                        _typingEnds = _root.DispatcherQueue.CreateTimer();
                        _typingEnds.Interval = TypingLasts;
                        _typingEnds.IsRepeating = false;
                        _typingEnds.Tick += (_, _) => _model.SetTyping(false);
                    }
                    _typingEnds.Stop();
                    _typingEnds.Start();
                    _model.SetTyping(true);
                    break;
            }
        }

        public FrameworkElement View => _root;
        public Person Friend { get; }

        /// <summary>The player's account on the service this conversation is with.</summary>
        public string? Account { get; }

        /// <summary>The conversation has the controller.</summary>
        public bool Active => _active;

        /// <summary>Kept while another friend is picked: a message on its way or not sent, or words in the box, would be lost with it.</summary>
        public bool HasUnsent => _model.HasUnsent;

        /// <summary>A message the next read settles: <see cref="InboxRead"/> is for this one too while it is put aside.</summary>
        public bool HasUnconfirmed => _model.HasUnconfirmed;

        /// <summary>The message box has the keyboard.</summary>
        public bool Typing => _box is { } box && box.FocusState != FocusState.Unfocused;

        /// <summary>The message box has the keyboard's focus (again).</summary>
        public void FocusBox()
        {
            if (!Typing) _box?.Focus(FocusState.Pointer);
        }

        /// <summary>Typing began or ended: the page makes room for the touch keyboard.</summary>
        public event Action? TypingChanged;

        /// <summary>
        /// Shows the last messages while friends are browsed: what was read before at once, and from the service only when
        /// its inbox says there are messages with this friend that weren't read yet.
        /// </summary>
        public void Preview()
        {
            ShowStop();
            if (_feed.Known(Friend.Key) is { } known) _model.Show(known);
            if ((_feed.Peek(Friend) != null && _feed.IsStale(Friend)) || _model.HasUnconfirmed) Ask();
            RenderLines();
            RefreshRow();
        }

        /// <summary>X on the friend: the conversation gets the controller, is read, and counts as opened.</summary>
        public void Enter()
        {
            if (_active) return;
            _active = true;
            _bottom.Opacity = 1;
            _feed.OpenKey = Friend.Key;
            ShowStop();
            if (!_asked || _feed.IsStale(Friend) || _model.HasUnconfirmed) Ask();
            else MarkSeen();
            RenderLines();
            RefreshRow();
        }

        public void CursorOnBox()
        {
            _model.Run(ChatViewModel.FocusAt, _model.TypeIndex);
            RefreshFocus();
        }

        /// <summary>Back to the friends, or the page was left. What was typed stays in the box while the friend is picked.</summary>
        public void Leave()
        {
            if (!_active) return;
            StopTyping("the conversation was left");
            _active = false;
            _bottom.Opacity = BrowsingOpacity;
            if (_feed.OpenKey == Friend.Key) _feed.OpenKey = null;
            RefreshFocus();
        }

        /// <summary>The service's inbox was read while this is on screen.</summary>
        public void InboxRead()
        {
            // Read again only for something: a message newer than what is shown, or one from here still to be checked.
            if (_model.Status == ChatStatus.Loading && _asked) return;
            bool news = _feed.Peek(Friend) != null && _feed.IsStale(Friend);
            if (news || _model.HasUnconfirmed || (_active && _model.Status == ChatStatus.Failed)) Ask();
        }

        private void Ask()
        {
            _asked = true;
            _ = _model.LoadAsync();
        }

        // ── Controller ──────────────────────────────────────────────────

        public bool HandleInput(PadButton button)
        {
            // Everything until B is the conversation's: nothing falls through to the list beside it.
            switch (button)
            {
                case PadButton.Left when _model.Run(ChatViewModel.FocusPrevious):
                case PadButton.Right when _model.Run(ChatViewModel.FocusNext):
                    UiSound.Play(ElementSoundKind.Focus);
                    RefreshFocus();
                    break;
                case PadButton.Up: ScrollBy(-ScrollStep); break;
                case PadButton.Down: ScrollBy(ScrollStep); break;
                case PadButton.A:
                    if (_model.Run(ChatViewModel.Press)) UiSound.Play(ElementSoundKind.Invoke);
                    break;
                case PadButton.Y: _model.Run(ChatViewModel.Type); break;
                case PadButton.B:
                    UiSound.Play(ElementSoundKind.GoBack);
                    _model.Run(ChatViewModel.Close);
                    break;
            }
            return true;
        }

        /// <param name="brief">The page is too narrow for every word: B is only "Back".</param>
        public void AddHints(List<(string Glyph, string Label)> hints, bool brief = false)
        {
            if (Typing)
            {
                hints.Add(("B", L10n.Get("Done")));
                return;
            }
            var row = _model.Row;
            var kind = _model.Focus < row.Count ? row[_model.Focus].Kind : ChatRowKind.Type;
            hints.Add(("A", L10n.Get(kind switch { ChatRowKind.Retry => "TryAgain", ChatRowKind.Type => "ChatType", _ => "ChatSend" })));
            if (kind is ChatRowKind.Reply or ChatRowKind.Send) hints.Add(("Y", L10n.Get("ChatType")));
            hints.Add(("↑↓", L10n.Get("ChatScroll")));
            hints.Add(("B", L10n.Get(brief ? "Back" : "ChatBack")));
        }

        /// <summary>The ring on the place the cursor is on, while the conversation has the controller.</summary>
        public void RefreshFocus()
        {
            bool cursor = _active && _host.LauncherIsActive;
            bool typing = Typing;
            int focus = _model.Focus;
            for (int i = 0; i < _replyChips.Count; i++) Ring(_replyChips[i], cursor && !typing && i == focus);
            if (_boxFrame != null) Ring(_boxFrame, cursor && (typing || focus == _model.TypeIndex));
            if (_sendChip != null) Ring(_sendChip, cursor && !typing && focus == _model.TypeIndex + 1);
            for (int i = 0; i < _stopChips.Count; i++) Ring(_stopChips[i], cursor && i == focus);
            // Keep the focused quick reply in view when the row is wider than the panel.
            if (focus != _shownFocus && focus < _replyChips.Count) _replyChips[focus].StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true });
            _shownFocus = focus;
            if (_active) _host.UpdateFooter();
        }

        private static void Ring(Border chip, bool on)
        {
            var brush = on ? Palette.FocusRingBrush : NoRing;
            if (chip.BorderBrush != brush) chip.BorderBrush = brush;
        }

        // ── Typing ──────────────────────────────────────────────────────

        private void BeginTyping()
        {
            if (_box == null) return;
            _enter(true);
            _model.Run(ChatViewModel.FocusAt, _model.TypeIndex);
            _box.Focus(FocusState.Keyboard); // GotFocus tells the shell
            _box.SelectionStart = _box.Text.Length;
            OnScreenKeyboard.Show();
            RefreshFocus();
        }

        /// <summary>The box lets go of the keyboard; its text stays. With text in it the cursor goes to Send, one press away.</summary>
        public void StopTyping(string why)
        {
            if (!Typing) return;
            _host.TypingEnded(why);
            OnScreenKeyboard.Hide();
            _host.FocusShell();
            if (_model.Draft.Length > 0) _model.Run(ChatViewModel.FocusAt, _model.Row.Count - 1);
            RefreshFocus();
        }

        private void OnBoxKey(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                // Only the player's Enter sends; empty text sends nothing.
                if (_model.Run(ChatViewModel.Send)) StopTyping("sent");
            }
            else if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                StopTyping("Escape");
            }
        }

        // ── Updates ─────────────────────────────────────────────────────

        private void OnChanged()
        {
            if (_box != null && _box.Text != _model.Draft) _box.Text = _model.Draft;
            if ((_loadingOlder && _model.CanLoadOlder) || !_model.HasOlder) _loadingOlder = false;
            RenderLines();
            RefreshRow();
        }

        /// <summary>Read here: not unread any more, and the inbox's next answer with this message isn't news.</summary>
        private void MarkSeen()
        {
            if (_model.Status != ChatStatus.Ready || _feed.Covered) return;
            _feed.Saw(Friend, _model.Newest);
        }

        private void RefreshRow()
        {
            bool stopped = _model.Stopped != ChatStop.None;
            _stopNote.Visibility = _stopRow.Visibility = stopped ? Visibility.Visible : Visibility.Collapsed;
            foreach (var part in _bottom.Children)
                if (part != _stopRow && part != _repliesScroll) part.Visibility = stopped ? Visibility.Collapsed : Visibility.Visible;
            if (_repliesScroll != null) _repliesScroll.Visibility = stopped || _compact ? Visibility.Collapsed : Visibility.Visible;
            if (stopped) _stopBody.Text = _model.Stopped switch
            {
                ChatStop.Refused => L10n.Format("ChatStoppedRefusedBody0", Friend.ServiceName),
                ChatStop.SignInEnded => L10n.Format("ChatStoppedSignInBody0", Friend.ServiceName),
                ChatStop.TurnedOff => L10n.Format("ChatStoppedOffBody0", Friend.ServiceName),
                _ => L10n.Get("ChatStoppedBody"),
            };
            if (stopped) _stopTitle.Text = L10n.Format(_model.Stopped switch
            {
                ChatStop.TooMuch => "ChatStoppedTooMuch0", ChatStop.SignInEnded => "ChatStoppedSignIn0", ChatStop.Elsewhere => "ChatStoppedElsewhere0",
                ChatStop.NoAnswer => "ChatStoppedNoAnswer0", ChatStop.Often => "ChatStoppedOften0", ChatStop.TurnedOff => "ChatStoppedOff0", _ => "ChatStoppedRefused0",
            }, Friend.ServiceName);
            double opacity = _model.Sending ? 0.5 : 1;
            foreach (var chip in _replyChips) chip.Opacity = opacity;
            if (_sendChip != null)
            {
                _sendChip.Visibility = _model.Draft.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                _sendChip.Opacity = opacity;
            }
            RefreshFocus();
        }

        private void ScrollBy(double dy)
        {
            if (dy < 0 && _scroll.VerticalOffset <= 1)
            {
                LoadOlder();
                return;
            }
            _scroll.ChangeView(null, Math.Clamp(_scroll.VerticalOffset + dy, 0, _scroll.ScrollableHeight), null, false);
        }

        /// <summary>The page of messages before the ones shown, which stay where they are once it's in.</summary>
        private void LoadOlder()
        {
            if (!_model.CanLoadOlder || !_model.Run(ChatViewModel.Older)) return;
            _loadingOlder = true;
            RenderLines();
        }

        /// <summary>While typing there is room only for the messages and the box: the quick replies step aside.</summary>
        public void Compact(bool on)
        {
            _compact = on;
            if (_repliesScroll != null) _repliesScroll.Visibility = on || _model.Stopped != ChatStop.None ? Visibility.Collapsed : Visibility.Visible;
            if (_typeGlyph != null) _typeGlyph.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            _pendingScroll = (true, 0);
        }

        // ── The conversation ────────────────────────────────────────────

        private void RenderLines()
        {
            var lines = _model.Lines;
            string key = $"{_model.Status}|{_asked}|{_active}|{_model.HasOlder}|{_loadingOlder}|{_model.Stopped}|{_model.FriendTyping}|" + string.Join(",", lines.Select(l => $"{l.Id}:{l.State}:{l.Text?.GetHashCode() ?? 0}"));
            if (key == _linesKey) return;
            bool first = _lines.Children.Count == 0;
            _linesKey = key;

            _note.Visibility = lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (lines.Count == 0)
            {
                _lines.Children.Clear();
                _firstLineId = null;
                _note.Text = _model.Stopped != ChatStop.None ? "" : !_asked ? L10n.Get("ChatNoRecent") : _model.Status switch
                {
                    ChatStatus.Loading => L10n.Get("ChatLoading"),
                    ChatStatus.Failed => L10n.Get("ChatCouldntLoad"),
                    _ => L10n.Format("ChatEmpty", Friend.Name),
                };
                return;
            }

            // At the end (or opening): stay at the end. Older messages added above: keep what was in view where it was.
            // Anything else (a new message while scrolled up) leaves the scroll as it is.
            string firstId = lines[0].Id;
            bool olderAbove = !first && firstId != _firstLineId && _firstLineId != null;
            _firstLineId = firstId;
            double fromBottom = _scroll.ExtentHeight - _scroll.VerticalOffset;
            bool atEnd = first || _scroll.ScrollableHeight - _scroll.VerticalOffset < 40;
            _pendingScroll = atEnd ? (true, 0) : olderAbove ? (false, fromBottom) : null;

            _lines.Children.Clear();
            if (_model.HasOlder && _active)
            {
                var older = new TextBlock
                {
                    Text = L10n.Get(_loadingOlder ? "ChatLoadingOlder" : "ChatOlderAbove"), FontSize = TypeRamp.Caption,
                    Foreground = new SolidColorBrush(Palette.TextTertiary), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6),
                };
                older.Tapped += (_, _) => LoadOlder();
                _lines.Children.Add(older);
            }
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var before = i > 0 ? lines[i - 1] : null;
                var after = i + 1 < lines.Count ? lines[i + 1] : null;
                bool startsRun = before == null || before.Mine != line.Mine || line.At - before.At > RunGap;
                bool endsRun = after == null || after.Mine != line.Mine || after.At - line.At > RunGap;
                _lines.Children.Add(Line(line, startsRun, endsRun));
            }
            if (_model.FriendTyping)
                _lines.Children.Add(new TextBlock
                {
                    Text = L10n.Format("ChatTyping0", Friend.Name), FontSize = TypeRamp.Caption, FontStyle = Windows.UI.Text.FontStyle.Italic,
                    Foreground = new SolidColorBrush(Palette.TextTertiary), Margin = new Thickness(4, 4, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis,
                });
            // Also once laid out, for when the lines' size didn't change (SizeChanged then doesn't come).
            _root.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, ApplyPendingScroll);
        }

        private FrameworkElement Line(ChatLine line, bool startsRun, bool endsRun)
        {
            var align = line.Mine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            var stack = new StackPanel { Spacing = 3, HorizontalAlignment = align, Margin = new Thickness(0, startsRun ? 6 : 0, 0, 0) };
            var ink = new SolidColorBrush(line.Mine ? Palette.TextOnAccent : Palette.Text);
            var body = new StackPanel { Spacing = 4 };
            // Each message reads in its own direction, whatever language Scarlett is in.
            if ((line.Text is { Length: > ChatText.MostShown } whole ? whole[..ChatText.MostShown] + "…" : line.Text) is string text)
                body.Children.Add(new TextBlock { Text = text, FontSize = TypeRamp.Body, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.DetectFromContent, Foreground = ink });
            if (line.HasOther && ExtraWords(line.Extra) is var (glyph, what))
            {
                var named = new Grid { ColumnSpacing = 10 };
                named.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                named.ColumnDefinitions.Add(new ColumnDefinition());
                named.Children.Add(new FontIcon { Glyph = glyph, FontSize = TypeRamp.Title, Foreground = ink, VerticalAlignment = VerticalAlignment.Center });
                var words = new StackPanel();
                words.Children.Add(new TextBlock { Text = what, FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = ink });
                words.Children.Add(new TextBlock { Text = L10n.Format("ChatSeeIn0", Friend.ServiceName), FontSize = TypeRamp.Caption, TextWrapping = TextWrapping.Wrap, Foreground = ink, Opacity = 0.7 });
                Grid.SetColumn(words, 1);
                named.Children.Add(words);
                body.Children.Add(named);
            }
            else if (line.HasOther)
                body.Children.Add(new TextBlock
                {
                    Text = L10n.Get("ChatUnsupported"), FontSize = TypeRamp.BodySmall, FontStyle = Windows.UI.Text.FontStyle.Italic,
                    TextWrapping = TextWrapping.Wrap, Foreground = ink, Opacity = 0.7,
                });
            stack.Children.Add(new Border
            {
                Child = body, MaxWidth = BubbleWidth, HorizontalAlignment = align, Padding = new Thickness(12, 7, 12, 8), CornerRadius = Theming.Shape.CornerXL,
                Background = line.Mine ? Palette.AccentBrush : new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)), Opacity = line.State == ChatLineState.Sending ? 0.6 : 1,
            });
            string? under = line.State switch
            {
                ChatLineState.Sending => L10n.Get("ChatSending"),
                ChatLineState.Unconfirmed => L10n.Get("ChatUnconfirmed"),
                ChatLineState.Unlisted => L10n.Format("ChatUnlisted0", Friend.ServiceName),
                ChatLineState.Failed => line.Why switch
                {
                    ChatSend.NotAllowed => L10n.Format("ChatNotAllowed0", Friend.ServiceName),
                    ChatSend.TooFast => L10n.Get("ChatTooFast"),
                    _ => L10n.Get("ChatCouldntSend"),
                },
                _ => endsRun ? When(line.At) : null,
            };
            if (under != null)
                stack.Children.Add(new TextBlock
                {
                    Text = under, FontSize = TypeRamp.Caption, HorizontalAlignment = align, Margin = new Thickness(4, 0, 4, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = BubbleWidth,
                    Foreground = new SolidColorBrush(line.State == ChatLineState.Failed ? Palette.DangerText : Palette.TextTertiary),
                });
            return stack;
        }

        /// <summary>The icon and words for what a message holds besides text; null for something unknown.</summary>
        private static (string Glyph, string Words)? ExtraWords(ChatExtra extra) => extra switch
        {
            ChatExtra.Picture => ("\uEB9F", L10n.Get("ChatPicture")),
            ChatExtra.Sticker => ("\uE76E", L10n.Get("ChatSticker")),
            ChatExtra.Clip => ("\uE714", L10n.Get("ChatClip")),
            ChatExtra.Voice => ("\uE720", L10n.Get("ChatVoice")),
            ChatExtra.Game => ("\uE7FC", L10n.Get("ChatGame")),
            _ => null,
        };

        /// <summary>"14:05" today, "Mon 14:05" this week, "3 Dec" before that.</summary>
        public static string When(DateTimeOffset at)
        {
            var local = at.ToLocalTime();
            var today = DateTime.Now.Date;
            var culture = CultureInfo.CurrentCulture;
            string clock = local.ToString(SettingsStore.Data.Clock24h ? "HH:mm" : "h:mm tt", culture);
            if (local.Date == today) return clock;
            if ((today - local.Date).TotalDays < 7) return local.ToString("ddd ", culture) + clock;
            return local.ToString("d MMM", culture);
        }

        private void ToEnd()
        {
            _pendingScroll = (true, 0);
            _root.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, ApplyPendingScroll);
        }

        private void ApplyPendingScroll()
        {
            if (_pendingScroll is not { } pending || _scroll.ViewportHeight <= 0) return;
            _pendingScroll = null;
            double target = pending.ToEnd ? _scroll.ScrollableHeight : _scroll.ExtentHeight - pending.FromBottom;
            _scroll.ChangeView(null, Math.Clamp(target, 0, _scroll.ScrollableHeight), null, true);
        }

        // ── Parts ───────────────────────────────────────────────────────

        private static TextBlock Label(string text, Windows.UI.Text.FontWeight weight) => new()
        {
            Text = text, FontSize = TypeRamp.BodySmall, FontWeight = weight, VerticalAlignment = VerticalAlignment.Center,
        };

        private static Border Chip(UIElement content, double height) => new()
        {
            Height = height, CornerRadius = Theming.Shape.PillCorner(height), Padding = new Thickness(14, 0, 14, 0), BorderThickness = Theming.Shape.FocusRingThickness,
            BorderBrush = NoRing, Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)), Child = content,
        };
    }
}
