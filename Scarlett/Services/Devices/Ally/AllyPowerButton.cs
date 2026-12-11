using Scarlett.Services.Power;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The Ally's power button, where Enhanced sleep was measured: every Ally can run it, a newer one Scarlett doesn't
    /// know yet too. Whether raw input hears the button depends on the model (its Xbox button tells), so a newer one
    /// is judged as unknown.
    /// </summary>
    internal sealed class AllyPowerButton : IPowerButton
    {
        private readonly AllyModel _model;
        private readonly bool _known;

        /// <param name="known">One of <see cref="AllyModel.Models"/>, not a newer Ally made up from its board code.</param>
        internal AllyPowerButton(AllyModel model, bool known) => (_model, _known) = (model, known);

        public bool CanRun => true;
        public bool? HasXboxButton => _known ? _model.HasXboxButton : null;
        public bool NeedsTraceFamily => true;

        /// <summary>
        /// Every Ally has its power button on the top edge at the right: just past the screen's corner on the Xbox Ally
        /// models (so the hint sits in the corner), a little further in on the ROG Ally and Ally X.
        /// </summary>
        public double HintInset => _known && _model.BoardPrefix is "RC71L" or "RC72L" ? 0.09 : 0.058;
        public HintSide HintEdgeSide => HintSide.Right;

        /// <summary>The panel-off experiment (scripts/experiments/panel-off-test.ps1) ran on an Ally.</summary>
        public bool PanelOffProven => true;
    }
}
