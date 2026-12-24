using Scarlett.Controls;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Whether a row can take the cursor (<see cref="PadRowFocus"/>, the rule behind PadRow.Selectable). The
    /// settings-list half was the wrong way round once — `settingsList ||` where it wanted `!settingsList ||` — so a
    /// blocked row stayed selectable there: greyed out under the cursor, and A acted on a row that said it couldn't
    /// work now.
    /// </summary>
    public sealed class PadRowFocusTests
    {
        [Fact]
        public void HeadingsSwitchedOffRowsAndFactsNeverTakeTheCursor()
        {
            foreach (bool settingsList in new[] { true, false })
            {
                Assert.False(PadRowFocus.Selectable(header: true, enabled: true, fact: false, settingsList, null));
                Assert.False(PadRowFocus.Selectable(header: false, enabled: false, fact: false, settingsList, null));
                Assert.False(PadRowFocus.Selectable(header: false, enabled: true, fact: true, settingsList, null));
            }
        }

        [Fact]
        public void ASettingsListSkipsTheRowBlockedNowAndKeepsTheRest()
        {
            Assert.False(PadRowFocus.Selectable(false, true, false, settingsList: true, () => "Driver installing"));
            Assert.True(PadRowFocus.Selectable(false, true, false, settingsList: true, () => null));
            Assert.True(PadRowFocus.Selectable(false, true, false, settingsList: true, null));
        }

        [Fact]
        public void APlainListNeverConsultsAReason()
        {
            // Only settings rows carry a reason, and none is greyed out in a plain list: the cursor stays on the row.
            Assert.True(PadRowFocus.Selectable(false, true, false, settingsList: false, () => "Driver installing"));
        }
    }
}
