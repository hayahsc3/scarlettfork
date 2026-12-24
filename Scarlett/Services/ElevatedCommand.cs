using Scarlett.Services.Sleep;
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Scarlett.Services
{
    /// <summary>
    /// A script on its way to powershell.exe as administrator (<see cref="ElevatedCommand.Stage"/>): the file it was
    /// written to, and the arguments that check and run it. Dispose it once PowerShell has ended; that removes the file.
    /// </summary>
    internal sealed class StagedScript : IDisposable
    {
        internal StagedScript(string file, string arguments) => (File, Arguments) = (file, arguments);

        public string File { get; }

        /// <summary>The arguments for powershell.exe (Verb "runas").</summary>
        public string Arguments { get; }

        public void Dispose() => ElevatedCommand.TryDelete(File);
    }

    /// <summary>
    /// Runs a PowerShell script through powershell.exe as administrator (Verb "runas"). The script is written to a plain
    /// file, and the command line holds only a short check: it reads the file into memory once, compares the SHA-256 of
    /// those very bytes with the hash the app took of the text it built, and only then runs them. Any program of the
    /// user's can change the file, but a changed one doesn't run (<see cref="MismatchExit"/>), and there is no moment
    /// between the check and the run to change it in. The hash is part of the command the admin prompt approves, so the
    /// script can be trusted as much as when it was on the command line itself.
    /// <para>
    /// It used to go on the command line, compressed and in Base64, because Windows caps that at 32,767 characters and
    /// the longest handoff is about 33,000. A hidden PowerShell unpacking Base64 is also what malware looks like:
    /// Microsoft Defender blocked it as Trojan:Win32/ClickFix.DBU!MTB, and the switch to Scarlett failed with error 5. With
    /// Windows' usual setting the admin prompt appears and the refusal comes once it is approved; where Windows gives admin
    /// rights without asking, no prompt is seen at all. A readable script in a file hides nothing from security software,
    /// and has no length limit.
    /// </para>
    /// Kept apart from the callers so it can be checked without Windows. The app goes through <see cref="ElevatedScripts"/>.
    /// </summary>
    internal static class ElevatedCommand
    {
        /// <summary>PowerShell's exit code when the file is missing or isn't the script the app wrote: nothing ran. No script ends with it.</summary>
        internal const int MismatchExit = 90;

        /// <summary>A script file older than this was left by a run that never got to remove it (Scarlett was closed).</summary>
        private static readonly TimeSpan LeftOver = TimeSpan.FromDays(1);

        /// <summary>The longest command line Windows starts a program with, in characters.</summary>
        internal const int MaxCommandLine = 32767;

        /// <summary>
        /// What is kept back for powershell.exe's own path, which Windows puts in front of the arguments (quoted, up to
        /// MAX_PATH), and the space after it.
        /// </summary>
        internal const int ProgramReserve = 300;

        /// <summary>The longest arguments <see cref="Readable"/> hands out.</summary>
        internal const int MaxArguments = MaxCommandLine - ProgramReserve;

        private const string Switches = "-NoProfile -NonInteractive -WindowStyle Hidden -Command ";

        // As the script is written and read back: UTF-8 without a byte order mark.
        private static readonly UTF8Encoding Utf8 = new(false);

        /// <summary>
        /// Writes <paramref name="script"/> to a new file in <paramref name="folder"/> and returns it with the arguments
        /// that run it, or null when the folder's path can't go into a script. Throws when the file can't be written.
        /// </summary>
        internal static StagedScript? Stage(string script, string folder)
        {
            string file = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".ps1");
            byte[] text = Utf8.GetBytes(script);
            if (Arguments(file, Convert.ToHexString(SHA256.HashData(text))) is not { } arguments) return null;
            Directory.CreateDirectory(folder);
            RemoveLeftOver(folder);
            using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.Write(text);
            return new StagedScript(file, arguments);
        }

        /// <summary>
        /// The arguments for powershell.exe that run the script in <paramref name="file"/> if its SHA-256 is
        /// <paramref name="sha256"/>, or null when either can't go into a script. In one pair of double quotes, which
        /// <see cref="Loader"/> never holds; powershell.exe is started directly (ShellExecute, "runas"), never through cmd.
        /// </summary>
        internal static string? Arguments(string file, string sha256) =>
            Loader(file, sha256) is { } loader ? Switches + "\"" + loader + "\"" : null;

        /// <summary>
        /// Reads the file, checks it and dot-sources it, so its functions and variables live where they would have at the
        /// top of the command and its <c>exit</c> ends PowerShell with its code. The script runs only inside the branch for
        /// a matching hash, so nothing runs if the check itself fails. A file that can't be read has no hash, so it ends
        /// the same way as a wrong one. Works in Windows PowerShell 5.1.
        /// </summary>
        internal static string? Loader(string file, string sha256)
        {
            if (!PanelOffSetupScript.ValidFolder(file) || sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit)) return null;
            return $"$scarlettBytes = [IO.File]::ReadAllBytes('{PanelOffSetupScript.Quote(file)}'); "
                + "$scarlettHash = -join ([Security.Cryptography.SHA256]::Create().ComputeHash($scarlettBytes) | ForEach-Object { $_.ToString('X2') }); "
                + $"if ($scarlettHash -eq '{sha256.ToUpperInvariant()}') {{ "
                + "$scarlettScript = [scriptblock]::Create((New-Object System.Text.UTF8Encoding($false)).GetString($scarlettBytes)); "
                + "Remove-Variable scarlettBytes, scarlettHash; "
                + $". $scarlettScript }} else {{ exit {MismatchExit} }}";
        }

        /// <summary>
        /// The arguments that run <paramref name="script"/> as it is, readable on the command line, or null when it is too
        /// long for that. Only for a script that has to work in PowerShell's constrained language mode too (an App Control
        /// or AppLocker policy), as the frame counter's setup does: there even an administrator can't check and run a file
        /// the way <see cref="Loader"/> does. The script goes in one pair of double quotes, written the way Windows programs
        /// take an argument apart (<see cref="Quote"/>); it keeps its line breaks.
        /// </summary>
        internal static string? Readable(string script)
        {
            string arguments = Switches + Quote(script);
            return arguments.Length <= MaxArguments ? arguments : null;
        }

        /// <summary>
        /// One argument in double quotes: a double quote inside gets a backslash, and backslashes right before a double quote
        /// (or the end) are doubled; every other character stands for itself.
        /// </summary>
        internal static string Quote(string argument)
        {
            var quoted = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in argument)
            {
                if (c == '\\') { backslashes++; continue; }
                quoted.Append('\\', c == '"' ? 2 * backslashes + 1 : backslashes).Append(c);
                backslashes = 0;
            }
            return quoted.Append('\\', 2 * backslashes).Append('"').ToString();
        }

        /// <summary>
        /// Windows PowerShell by its full path: a bare name could be answered by another program of that name, and this one
        /// runs as administrator.
        /// </summary>
        internal static string PowerShell => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");

        /// <summary>
        /// Whether the script was kept from running by something other than the player declining the prompt (1223).
        /// <paramref name="startError"/>, the Win32 error of a start that failed: access denied (what Defender's block
        /// gives), a virus found (225, 226), or blocked by policy (1260). <paramref name="exitCode"/>, PowerShell's own:
        /// the file was missing or changed (<see cref="MismatchExit"/>), as when security software removed it.
        /// </summary>
        internal static bool Blocked(int? startError, int? exitCode) =>
            startError is 5 or 225 or 226 or 1260 || exitCode == MismatchExit;

        private static void RemoveLeftOver(string folder)
        {
            try
            {
                foreach (string file in Directory.GetFiles(folder, "*.ps1"))
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > LeftOver) TryDelete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        internal static void TryDelete(string file)
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
