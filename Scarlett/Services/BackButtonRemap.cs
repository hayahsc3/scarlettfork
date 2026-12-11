using Scarlett.Models;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>One write to the controller: a back button set to send a controller button, or (Target null) disabled.</summary>
    internal readonly record struct BackButtonStep(string Button, GamepadInputId? Target);

    /// <summary>
    /// Which back buttons the controller should send as controller buttons, and what to write to get there. The maps
    /// decide (a press set to a controller button, <see cref="DeviceFunction.Pad"/>); the controller keeps what it is
    /// told, and nothing can be read back from it, so what was written is kept by the caller: what Scarlett sent in this
    /// run, and the buttons Scarlett has left a mapping on (kept between runs). A button Scarlett never mapped is never
    /// written, so a mapping made in the maker's software stays. Free of Windows calls so it can be tested; the
    /// device's IBackButtonRemap does the writing, BackButtonRemapApplier the asking.
    /// </summary>
    internal static class BackButtonRemap
    {
        /// <summary>
        /// The controller state the maps want in a context (gameKey as for <see cref="DeviceButtons.Resolve"/>): for each
        /// button of the family that can be a controller button, in order, the controller button its press resolves to,
        /// or null (disabled) when its press is anything else, or when it has the Secondary function role: it then only
        /// holds the layer, so the controller must not send a button for it.
        /// </summary>
        internal static IReadOnlyDictionary<string, GamepadInputId?> Wanted(DeviceButtonSettings? settings, DeviceButtonFamily family, string? gameKey)
        {
            var wanted = new Dictionary<string, GamepadInputId?>();
            foreach (var button in DeviceButtons.RemappableOn(family))
                wanted[button.Id] = !DeviceButtons.IsLayerButton(settings, family, button.Id)
                    && DeviceButtons.Resolve(settings, button.Id, DeviceSlot.Press, gameKey, family) is { IsPad: true } f ? f.Pad : null;
            return wanted;
        }

        /// <summary>
        /// The writes that bring the controller to <paramref name="wanted"/>, in its order: a controller button where it
        /// differs from what was <paramref name="sent"/> in this run (or nothing was), and disabled only for a button in
        /// <paramref name="mapped"/> (one Scarlett left a mapping on) that wasn't sent disabled already. Forgetting
        /// <paramref name="sent"/> (the controller came back, Scarlett took control) writes everything Scarlett has set
        /// again.
        /// </summary>
        internal static IReadOnlyList<BackButtonStep> Plan(IReadOnlyDictionary<string, GamepadInputId?> wanted,
            IReadOnlyDictionary<string, GamepadInputId?> sent, IReadOnlyCollection<string> mapped)
        {
            var steps = new List<BackButtonStep>();
            foreach (var (button, target) in wanted)
            {
                bool known = sent.TryGetValue(button, out var last);
                if (target != null)
                {
                    if (!known || last != target) steps.Add(new BackButtonStep(button, target));
                }
                else if (mapped.Contains(button) && (!known || last != null)) steps.Add(new BackButtonStep(button, null));
            }
            return steps;
        }

        /// <summary>Handing the device back: every button Scarlett left a mapping on, disabled, in a stable order.</summary>
        internal static IReadOnlyList<BackButtonStep> HandBack(IReadOnlyCollection<string> mapped) =>
            mapped.OrderBy(button => DeviceButtons.Extra(button)?.Order ?? int.MaxValue).ThenBy(button => button, System.StringComparer.Ordinal)
                .Select(button => new BackButtonStep(button, null)).ToList();

        /// <summary>
        /// The buttons Scarlett has a mapping on after a step reached the controller: a controller button adds the
        /// button, disabled takes it off. A step that didn't reach it changes nothing.
        /// </summary>
        internal static void Record(BackButtonStep step, IDictionary<string, GamepadInputId?> sent, ICollection<string> mapped)
        {
            sent[step.Button] = step.Target;
            if (step.Target != null)
            {
                if (!mapped.Contains(step.Button)) mapped.Add(step.Button);
            }
            else mapped.Remove(step.Button);
        }
    }
}
