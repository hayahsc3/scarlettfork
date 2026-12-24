using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Text;

namespace Scarlett.Services.Sleep
{
    /// <summary>What gives the power button back when nothing of Scarlett is left to do it; see <c>PowerButtonGuard</c>.</summary>
    internal interface IPowerButtonGuard
    {
        /// <summary>
        /// Before the plans are changed, and again whenever they are checked: be ready to put <paramref name="originals"/>
        /// back. Does nothing when it already is. Never throws, and takes a bounded time.
        /// </summary>
        void Arm(IReadOnlyDictionary<Guid, ButtonAction> originals, Guid? active);
        /// <summary>The originals are back: nothing is left to guard. Never throws, and takes a bounded time.</summary>
        void Disarm();
    }

    /// <summary>
    /// The guard as a Windows task: its name, its command and its definition, kept free of Windows so they can be tested.
    /// The command runs in cmd, without a window, outside Scarlett's package, so it outlives a kill of all of Scarlett and
    /// an uninstall. It reads a pipe the daemon holds, which blocks until the daemon says <see cref="Done"/> (it has given
    /// the button back itself; nothing to do) or is gone, however it went. Then it writes the original values back, which
    /// are in the command itself: Scarlett's own files may be gone by then. The same task starts at sign-in, where no
    /// daemon holds the pipe yet, so after a power loss it puts them back at once. Afterwards it deletes itself.
    /// </summary>
    internal static class PowerButtonGuardTask
    {
        /// <summary>What the daemon writes to the pipe when there is nothing left to put back.</summary>
        public const string Done = "done";

        /// <summary>cmd takes a command line of at most 8191 characters.</summary>
        public const int LongestCommand = 7800;

        /// <summary>
        /// Whether to try setting the task up now. Each try that fails holds up the daemon's message loop, which handles
        /// the button, for seconds: where it failed three times in a row (Windows' task service blocked, security software
        /// stopping the command) it is tried again every 15 minutes, not at every look at the plans.
        /// </summary>
        /// <param name="failures">The tries that failed since the last one that worked.</param>
        /// <param name="sinceLastMs">Since the last of them.</param>
        public static bool TriesNow(int failures, long sinceLastMs) => failures < 3 || sinceLastMs >= 15 * 60_000;

        /// <summary>One per installed Scarlett (a development build has its own), so none takes another's away.</summary>
        public static string Name(string aumid) => "Scarlett-PowerButton-" + Clean(aumid.Split('!')[0]);

        /// <summary>One per Windows session, as the daemon is.</summary>
        public static string PipeName(string taskName, int sessionId) => $"{taskName}.{sessionId}";

        // The name goes into a command line: only what can't mean anything there.
        private static string Clean(string text) =>
            new(text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray());

        /// <summary>
        /// powercfg's arguments that put the values back, the active plan's first: those matter most when not all fit
        /// (<see cref="Command"/>). A power button action that isn't known goes to Sleep, as in
        /// <see cref="PowerButtonPlans.Restore"/>; a hibernate timeout that isn't known is left as it is.
        /// </summary>
        public static IReadOnlyList<string> Restores(IReadOnlyDictionary<Guid, ButtonAction> buttons,
            IReadOnlyDictionary<Guid, ButtonAction>? hibernate, Guid? active)
        {
            var list = new List<string>();
            foreach (var (plan, original) in Ordered(buttons, active))
            {
                Add("ac", plan, PowerButtonPlans.ButtonsSubgroup, PowerButtonPlans.PowerButtonAction, original.Ac ?? PowerButtonPlans.Sleep);
                Add("dc", plan, PowerButtonPlans.ButtonsSubgroup, PowerButtonPlans.PowerButtonAction, original.Dc ?? PowerButtonPlans.Sleep);
            }
            foreach (var (plan, original) in Ordered(hibernate ?? new Dictionary<Guid, ButtonAction>(), active))
            {
                if (original.Ac is uint ac) Add("ac", plan, HibernateTimeoutPlans.SleepSubgroup, HibernateTimeoutPlans.HibernateTimeout, ac);
                if (original.Dc is uint dc) Add("dc", plan, HibernateTimeoutPlans.SleepSubgroup, HibernateTimeoutPlans.HibernateTimeout, dc);
            }
            return list;

            void Add(string source, Guid plan, Guid subgroup, Guid setting, uint value) =>
                list.Add($"/set{source}valueindex {plan:D} {subgroup:D} {setting:D} {value}");
        }

        private static IEnumerable<KeyValuePair<Guid, ButtonAction>> Ordered(IReadOnlyDictionary<Guid, ButtonAction> plans, Guid? active) =>
            plans.OrderBy(p => p.Key != active).ThenBy(p => p.Key);

        /// <summary>
        /// conhost's arguments: cmd in a console nobody sees. As many of <paramref name="restores"/> as fit, in order.
        /// </summary>
        public static string Command(string taskName, string pipeName, IReadOnlyList<string> restores)
        {
            string start = "--headless %SystemRoot%\\System32\\cmd.exe /d /v:on /s /c \""
                + $"set x=& (set /p x=<\\\\.\\pipe\\{pipeName}) & if not \"!x!\"==\"{Done}\" (";
            // Setting the active plan again is what makes Windows use its changed values.
            string end = $"powercfg /setactive SCHEME_CURRENT & schtasks /delete /tn {taskName} /f)\"";
            var text = new StringBuilder(start);
            foreach (var restore in restores)
            {
                string step = $"powercfg {restore} & ";
                if (text.Length + step.Length + end.Length > LongestCommand) break;
                text.Append(step);
            }
            return text.Append(end).ToString();
        }

        /// <summary>
        /// The task: at this user's sign-in and when the daemon starts it, with the user's normal rights, on battery too,
        /// for as long as it takes. A second start ends the first, so there is never more than one.
        /// </summary>
        public static string Xml(string userSid, string command) => $"""
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>Scarlett</Author>
                <Description>Gives the power button back to Windows if Scarlett is ended or removed while it handles it. Only here while Scarlett handles the power button.</Description>
              </RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(userSid)}</UserId></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{SecurityElement.Escape(userSid)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>StopExisting</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <Hidden>true</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>%SystemRoot%\System32\conhost.exe</Command><Arguments>{SecurityElement.Escape(command)}</Arguments></Exec></Actions>
            </Task>
            """;
    }
}
