using Scarlett.Services;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The setup an update downloads: it only runs when it is, byte for byte, the one the release names.</summary>
    public sealed class UpdateDownloadTests : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("scarlett-update-").FullName;
        private string Setup => Path.Combine(_folder, "ScarlettSetup-0.2.9.exe");

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        // The SHA-256 of "abc", as FIPS 180-2 gives it.
        private const string AbcSha256 = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";

        /// <summary>A release whose setup is "abc".</summary>
        private static UpdateCheck.Release Abc(long size = 3) =>
            new(new Version(0, 2, 9), new Uri("https://github.com/Eltarras/scarlett/releases/download/v0.2.9/setup.exe"), Convert.FromHexString(AbcSha256), size);

        /// <summary>The server's answer, without a network.</summary>
        private sealed class Answer(string body, HttpStatusCode status = HttpStatusCode.OK, Action? asked = null) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                asked?.Invoke();
                return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes(body)) });
            }
        }

        private Task Install(HttpMessageHandler server, Action run, CancellationToken token = default) =>
            UpdateCheck.RunVerifiedAsync(new HttpClient(server), Abc(), Setup, run, key => key, token);

        [Fact]
        public async Task TheReleasesSetupRunsOnceItIsWholeAndNothingCanChangeItAnyMore()
        {
            int runs = 0;
            await Install(new Answer("abc"), () =>
            {
                runs++;
                Assert.Equal(3, new FileInfo(Setup).Length);
                Assert.Throws<IOException>(() => new FileStream(Setup, FileMode.Open, FileAccess.Write, FileShare.ReadWrite).Dispose());
            });
            Assert.Equal(1, runs);
            Assert.True(File.Exists(Setup), "Windows is still starting it");
        }

        [Theory]
        [InlineData("abd", HttpStatusCode.OK, "SetupDownloadCouldNotBeVerified")]     // a changed byte
        [InlineData("ab", HttpStatusCode.OK, "SetupDownloadCouldNotBeVerified")]      // broke off
        [InlineData("", HttpStatusCode.OK, "SetupDownloadCouldNotBeVerified")]
        [InlineData("abcd", HttpStatusCode.OK, "ScarlettSetupIsLargerThanExpected")]
        [InlineData("abc", HttpStatusCode.NotFound, null)]
        public async Task AnythingElseNeverRunsAndIsDeleted(string body, HttpStatusCode status, string? says)
        {
            bool ran = false;
            var error = await Record.ExceptionAsync(() => Install(new Answer(body, status), () => ran = true));
            Assert.False(ran, $"\"{body}\" ran as Scarlett's setup");
            Assert.NotNull(error);
            if (says != null) Assert.Equal(says, Assert.IsType<InvalidDataException>(error).Message);
            Assert.False(File.Exists(Setup), "the refused setup was left behind");
        }

        [Fact]
        public async Task ADownloadThatTakesTooLongNeverRunsAndIsDeleted()
        {
            using var limit = new CancellationTokenSource();
            bool ran = false;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Install(new Answer("abc", asked: limit.Cancel), () => ran = true, limit.Token));
            Assert.False(ran);
            Assert.False(File.Exists(Setup));
        }

        [Fact]
        public async Task ASetupWindowsDoesntStartIsDeletedAndThePlayerIsTold()
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Install(new Answer("abc"), () => throw new InvalidOperationException("not started")));
            Assert.Equal("not started", error.Message);
            Assert.False(File.Exists(Setup));
        }

        private static Task<bool> IsSetup(string content, long size = 3) => UpdateCheck.IsSetupAsync(Abc(size),
            new MemoryStream(Encoding.ASCII.GetBytes(content)), CancellationToken.None);

        [Fact]
        public async Task TheReleasesOwnSetupMayRun() => Assert.True(await IsSetup("abc"));

        [Fact]
        public async Task AChangedOrUnfinishedDownloadMayNotRun()
        {
            Assert.False(await IsSetup("abd"), "a setup with a changed byte would run");
            Assert.False(await IsSetup("ab"), "a download that broke off would run");
            Assert.False(await IsSetup(""), "an empty file would run");
            Assert.False(await IsSetup("abc", size: 4), "a setup of another size than the release's would run");
        }

        [Fact]
        public async Task TheWholeDownloadIsSaved()
        {
            var setup = new byte[200_000]; // more than one read
            for (int i = 0; i < setup.Length; i++) setup[i] = (byte)(i % 251);
            using var file = new MemoryStream();
            Assert.True(await UpdateCheck.SaveAsync(new MemoryStream(setup), file, 200_000, CancellationToken.None));
            Assert.Equal(setup, file.ToArray());
        }

        [Fact]
        public async Task ADownloadLargerThanTheReleaseSaysIsStoppedBeforeItFillsTheDisk()
        {
            using var file = new MemoryStream();
            Assert.False(await UpdateCheck.SaveAsync(new MemoryStream(new byte[1_000_000]), file, 100_000, CancellationToken.None));
            Assert.True(file.Length <= 100_000, $"{file.Length} bytes were saved of a setup of 100000");
        }
    }
}
