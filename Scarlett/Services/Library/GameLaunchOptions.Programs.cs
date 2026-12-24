using Scarlett.Models;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Scarlett.Services.Library
{
    /// <summary>What a program or a Steam game is started with, in a file of its own so it can be tested without Windows.</summary>
    internal static partial class GameLaunchOptions
    {
        internal static ProcessStartInfo Executable(Game game, string? options) => new(game.LaunchTarget, Append(game.LaunchArgs, options))
        {
            UseShellExecute = true,
            WorkingDirectory = game.WorkingDir ?? Path.GetDirectoryName(game.LaunchTarget) ?? "",
        };

        internal static uint? SteamAppId(Game game)
        {
            if (game.LaunchKind != LaunchKind.Uri || !Uri.TryCreate(game.LaunchTarget, UriKind.Absolute, out var uri)
                || uri.Scheme != "steam" || uri.Host is not ("rungameid" or "run") || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                return null;

            return uint.TryParse(uri.AbsolutePath.Trim('/'), NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id != 0 ? id : null;
        }

        internal static ProcessStartInfo Steam(string exe, uint appId, string options) =>
            new(exe, $"-applaunch {appId.ToString(CultureInfo.InvariantCulture)} {options}")
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
            };

        private static string Append(string? defaults, string? options) =>
            string.IsNullOrEmpty(options) ? defaults ?? "" : string.IsNullOrWhiteSpace(defaults) ? options : defaults + " " + options;
    }
}
