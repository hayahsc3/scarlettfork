namespace Scarlett.Services.Devices
{
    /// <summary>
    /// Which charge limit is really in force on a device that answers a write later (a Legion Go, through its helper):
    /// the choice is shown and saved at once, and put back to the last one the device took when it refuses. Used on one
    /// thread.
    /// </summary>
    internal sealed class ChargeLimitAnswers
    {
        private int _sent;

        /// <summary>The last limit the device took, as far as Scarlett knows; null when it never set one.</summary>
        public int? Taken { get; private set; }

        public ChargeLimitAnswers(int? taken) => Taken = taken;

        /// <summary>A limit was sent to be written: its number, for the answer.</summary>
        public int Send() => ++_sent;

        /// <summary>
        /// The device's answer to write <paramref name="number"/>. True when the choice has to go back to
        /// <see cref="Taken"/>: it was refused, and nothing newer was chosen since (that one's own answer decides).
        /// </summary>
        public bool GoesBack(int number, int percent, bool took)
        {
            if (took) Taken = percent;
            return !took && number == _sent;
        }
    }
}
