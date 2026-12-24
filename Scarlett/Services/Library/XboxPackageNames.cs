using System.Text.RegularExpressions;

namespace Scarlett.Services.Library
{
    /// <summary>Which of the installed Xbox packages are no games of their own. Apart from <see cref="GameSources"/> so it can be tested.</summary>
    internal static partial class XboxPackageNames
    {
        [GeneratedRegex(@"\bDLC\d*\b|Game Stub|Launch Tracker", RegexOptions.IgnoreCase)]
        private static partial Regex XboxAddOnPattern();

        /// <summary>A package with a game's config that is an add-on or a helper, by the name it shows or its package name.</summary>
        public static bool IsAddOn(string name, string packageName) =>
            XboxAddOnPattern().IsMatch(name) || XboxAddOnPattern().IsMatch(packageName);
    }
}
