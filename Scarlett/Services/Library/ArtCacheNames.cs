using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Scarlett.Services.Library
{
    /// <summary>The art cache's file names for pictures known only by their address.</summary>
    internal static class ArtCacheNames
    {
        /// <summary>A name for a picture's address that stays the same between runs, so the file is found again.</summary>
        public static string ForUrl(string url) =>
            "meta_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..24];

        /// <summary>
        /// A thumbnail named by an older version ("media_" or "thumb_" and eight hex digits). The digits were
        /// string.GetHashCode, which .NET changes with every run, so no later run finds the file.
        /// </summary>
        public static bool IsLostThumbnail(string name) =>
            name.Length == 14 && (name.StartsWith("media_", StringComparison.Ordinal) || name.StartsWith("thumb_", StringComparison.Ordinal))
            && name.Skip(6).All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
    }
}
