namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Whether Steam dropped a download, from looks at its manifest a second and a half apart. Steam rewrites that file
    /// while it works, so one look can find it missing, or locked, in the middle of a healthy download.
    /// </summary>
    internal sealed class SteamManifestPoll
    {
        /// <summary>This many looks in a row without the file mean Steam removed it.</summary>
        public const int Looks = 3;

        /// <summary>This many looks in a row that couldn't read it, about a minute, mean something else is wrong.</summary>
        public const int UnreadableLooks = 40;

        private int _missing, _unreadable;

        /// <summary>One look. True when the file has been gone long enough to say Steam removed the install.</summary>
        /// <param name="there">The file is there, whether or not it could be read just now.</param>
        public bool Removed(bool there)
        {
            _missing = there ? 0 : _missing + 1;
            return _missing >= Looks;
        }

        /// <summary>One look. True when the file has been there but unreadable for too long to be Steam writing it.</summary>
        public bool Unreadable(bool failed)
        {
            _unreadable = failed ? _unreadable + 1 : 0;
            return _unreadable >= UnreadableLooks;
        }
    }
}
