using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>Saving a downloaded setup and checking it is the release's before it runs, apart so it can be tested.</summary>
    public static partial class UpdateCheck
    {
        /// <summary>
        /// Downloads the release's setup to <paramref name="path"/> and calls <paramref name="run"/> once it is verified. When
        /// anything goes wrong, starting it included, the file is deleted and the error is the caller's.
        /// </summary>
        /// <param name="text">The app's text for a key.</param>
        internal static async Task RunVerifiedAsync(HttpClient client, Release release, string path, Action run, Func<string, string> text,
            CancellationToken token)
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    await DownloadAsync(client, release, file, text, token);

                // Keep the verified file open for reading until Windows starts setup.
                using var installer = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                if (!await IsSetupAsync(release, installer, token))
                    throw new InvalidDataException(text("SetupDownloadCouldNotBeVerified"));
                run();
            }
            catch
            {
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        private static async Task DownloadAsync(HttpClient client, Release release, Stream file, Func<string, string> text, CancellationToken token)
        {
            using var response = await client.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var download = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            if (!await SaveAsync(download, file, release.Size, token).ConfigureAwait(false))
                throw new InvalidDataException(text("ScarlettSetupIsLargerThanExpected"));
        }

        /// <summary>Writes a download to a file. False as soon as it is larger than the release says: it isn't the setup.</summary>
        internal static async Task<bool> SaveAsync(Stream download, Stream file, long size, CancellationToken token)
        {
            var buffer = new byte[81920];
            long total = 0;
            int count;
            while ((count = await download.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                total += count;
                if (total > size) return false;
                await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            }
            return true;
        }

        /// <summary>Whether a downloaded file is the release's setup, by its size and SHA-256.</summary>
        internal static async Task<bool> IsSetupAsync(Release release, Stream file, CancellationToken token) =>
            file.Length == release.Size && (await SHA256.HashDataAsync(file, token)).AsSpan().SequenceEqual(release.Sha256);
    }
}
