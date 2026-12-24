using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Windows.Foundation;

namespace Scarlett.Controls
{
    /// <summary>
    /// The mouse on what a controller moves its cursor over (tiles, rows, cards): pointing at one chooses it and one click opens
    /// it, on a living-room PC. A handheld's trackpad is part of its controller, so there a click chooses first, as a tap does.
    /// Choosing by pointing never scrolls or resizes anything: what is under the pointer stays there, so a click opens what
    /// was pointed at. Touch isn't heard here at all.
    /// </summary>
    internal sealed class MouseChoice
    {
        /// <summary>How often a moving pointer is looked at, and how little it moved since the last look to mean what is under it:
        /// one on its way somewhere else chooses nothing.</summary>
        private const int LookMs = 40;
        private const double Slow = 14;

        private static readonly ConditionalWeakTable<UIElement, Action<Point>> Areas = new();

        private readonly UIElement _root;
        private readonly DispatcherQueueTimer _look;
        private Point _at, _seen;
        /// <summary>The wheel turned: what is under a resting pointer may be something else now.</summary>
        private bool _wheel;

        /// <summary>Hears the mouse over <paramref name="root"/>. The timer only runs while the mouse moves.</summary>
        internal MouseChoice(UIElement root)
        {
            _root = root;
            _look = root.DispatcherQueue.CreateTimer();
            _look.Interval = TimeSpan.FromMilliseconds(LookMs);
            _look.Tick += (_, _) => Look();
            // Always heard: what kind of device this is can be set or changed while the page stands (Moved asks).
            root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) => Moved(e, wheel: false)), true);
            root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) => Moved(e, wheel: true)), true);
        }

        internal static bool IsMouse(PointerDeviceType device) => device is not (PointerDeviceType.Touch or PointerDeviceType.Pen);

        /// <summary>One click opens; otherwise the first only chooses.</summary>
        internal static bool Opens(PointerDeviceType device) => IsMouse(device) && DeviceProfile.IsLivingRoom;

        /// <summary>The back button on the mouse's side, anywhere over <paramref name="root"/>.</summary>
        internal static void OnBack(UIElement root, Action back) => root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!IsMouse(e.Pointer.PointerDeviceType) || !e.GetCurrentPoint(root).Properties.IsXButton1Pressed) return;
            e.Handled = true;
            NoTap(e.OriginalSource as DependencyObject);
            back();
        }), true);

        /// <summary>
        /// XAML tells a press of the mouse's side buttons as a tap on what is under the pointer too, once let go: Back over a
        /// switch turned it on. For that long no element there gives one.
        /// </summary>
        private static void NoTap(DependencyObject? under)
        {
            // A second press starts the wait anew, for what the first one quieted too.
            bool waiting = Quiet.Count > 0;
            for (var at = under; at != null; at = VisualTreeHelper.GetParent(at))
                if (at is UIElement { IsTapEnabled: true } element)
                {
                    element.IsTapEnabled = false;
                    Quiet.Add(element);
                }
            if (Quiet.Count == 0) return;
            if (_quietWait == null)
            {
                _quietWait = Quiet[^1].DispatcherQueue.CreateTimer();
                _quietWait.Interval = TimeSpan.FromMilliseconds(400);
                _quietWait.IsRepeating = false;
                _quietWait.Tick += (_, _) =>
                {
                    foreach (var element in Quiet) element.IsTapEnabled = true;
                    Quiet.Clear();
                };
            }
            if (waiting) _quietWait.Stop();
            _quietWait.Start();
        }

        /// <summary>What gives no tap until <see cref="_quietWait"/> is over. UI thread.</summary>
        private static readonly List<UIElement> Quiet = new();
        private static DispatcherQueueTimer? _quietWait;

        /// <param name="choose">Chooses what is at this point of <paramref name="area"/>, without scrolling or a sound.</param>
        internal static void On(UIElement area, Action<Point> choose) => Areas.AddOrUpdate(area, choose);

        private void Moved(PointerRoutedEventArgs e, bool wheel)
        {
            if (!Opens(e.Pointer.PointerDeviceType)) return;
            var point = e.GetCurrentPoint(_root);
            // Content moving under a resting pointer is told as movement too; a button held down is a drag.
            if (!wheel && (point.Position == _at || point.Properties.IsLeftButtonPressed)) return;
            _at = point.Position;
            _wheel |= wheel;
            if (_look.IsRunning) return;
            _seen = _at;
            _look.Start();
        }

        private void Look()
        {
            double moved = Math.Abs(_at.X - _seen.X) + Math.Abs(_at.Y - _seen.Y);
            _seen = _at;
            if (moved > Slow) return;
            // Still going slowly: chosen now, and looked at again.
            if (moved == 0 && !_wheel) _look.Stop();
            _wheel = false;
            // Someone typing isn't choosing: the pointer resting over a tile would take the search box's cursor away.
            if (!PointerHider.Hidden && FocusManager.GetFocusedElement(_root.XamlRoot) is not (TextBox or PasswordBox)) ChooseAt(_at);
        }

        /// <summary>Chooses what is at this point of the root. False when that is nothing with a cursor.</summary>
        internal bool ChooseAt(Point at)
        {
            // Asked in the window's own measure: the root is scaled inside it (the interface size, a TV, a dock).
            var inWindow = _root.TransformToVisual(null).TransformPoint(at);
            var hit = VisualTreeHelper.FindElementsInHostCoordinates(inWindow, _root).FirstOrDefault();
            for (DependencyObject? element = hit; element != null; element = VisualTreeHelper.GetParent(element))
            {
                if (element is not UIElement area || !Areas.TryGetValue(area, out var choose)) continue;
                choose(_root.TransformToVisual(area).TransformPoint(at));
                return true;
            }
            return false;
        }

        /// <summary><paramref name="element"/> is at this point of <paramref name="area"/>.</summary>
        internal static bool IsAt(FrameworkElement element, UIElement area, Point at)
        {
            if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
            var origin = element.TransformToVisual(area).TransformPoint(default);
            return at.X >= origin.X && at.Y >= origin.Y && at.X < origin.X + element.ActualWidth && at.Y < origin.Y + element.ActualHeight;
        }
    }
}
