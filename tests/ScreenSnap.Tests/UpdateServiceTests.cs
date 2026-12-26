using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ScreenSnap.Models;
using ScreenSnap.Services;
using Xunit;

namespace ScreenSnap.Tests;

public sealed class UpdateServiceTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_responder(request));
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    [Fact]
    public void TryParseNormalizedVersion_ParsesVPrefixTwoThreeFourPartsAndPreRelease_AndRejectsInvalid()
    {
        Assert.True(UpdateService.TryParseNormalizedVersion("v1.0.0", out Version v1));
        Assert.Equal(new Version(1, 0, 0, 0), v1);

        Assert.True(UpdateService.TryParseNormalizedVersion("v1.0.1", out Version v101));
        Assert.True(v101 > v1);

        Assert.True(UpdateService.TryParseNormalizedVersion("v2.0", out Version v2));
        Assert.True(UpdateService.TryParseNormalizedVersion("1.9.9", out Version v199));
        Assert.True(v2 > v199);

        Assert.True(UpdateService.TryParseNormalizedVersion("V1.2.3.4-beta.1+build42", out Version vPre));
        Assert.Equal(new Version(1, 2, 3, 4), vPre);

        Assert.False(UpdateService.TryParseNormalizedVersion("", out _));
        Assert.False(UpdateService.TryParseNormalizedVersion("   ", out _));
        Assert.False(UpdateService.TryParseNormalizedVersion("abc", out _));
        Assert.False(UpdateService.TryParseNormalizedVersion(null, out _));
    }

    [Fact]
    public async Task CheckForUpdatesAsync_WhenNewerReleaseExists_ReturnsUpdateAvailableWithDownloadUrlDigestAndNotes()
    {
        const string digestHex = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        string? seenUserAgent = null;
        string? seenUrl = null;

        var handler = new StubHttpMessageHandler(req =>
        {
            seenUserAgent = req.Headers.UserAgent.ToString();
            seenUrl = req.RequestUri?.ToString();
            return JsonResponse($$"""
            {
              "tag_name": "v1.2.0",
              "draft": false,
              "prerelease": false,
              "body": "Добавлено автообновление",
              "html_url": "https://github.com/artemii258/ScreenSnap/releases/tag/v1.2.0",
              "assets": [
                {
                  "name": "ScreenSnap-Setup.exe",
                  "browser_download_url": "https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/ScreenSnap-Setup.exe",
                  "size": 2535441,
                  "digest": "sha256:{{digestHex}}"
                },
                {
                  "name": "ScreenSnap-Setup.exe.sha256",
                  "browser_download_url": "https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/ScreenSnap-Setup.exe.sha256",
                  "size": 90
                }
              ]
            }
            """);
        });

        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 0, 0, 0));

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.Equal("https://api.github.com/repos/artemii258/ScreenSnap/releases/latest", seenUrl);
        Assert.Contains("ScreenSnap", seenUserAgent);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.NotNull(result.Update);
        Assert.Equal(new Version(1, 2, 0, 0), result.Update!.Version);
        Assert.Equal("v1.2.0", result.Update.TagName);
        Assert.Equal("Добавлено автообновление", result.Update.ReleaseNotes);
        Assert.Equal("ScreenSnap-Setup.exe", result.Update.InstallerFileName);
        Assert.Equal(2535441, result.Update.InstallerSizeBytes);
        Assert.Equal(digestHex, result.Update.ExpectedSha256);
        Assert.EndsWith("ScreenSnap-Setup.exe.sha256", result.Update.Sha256FileUrl);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_WhenSameOrOlderVersion_ReturnsUpToDate()
    {
        var handler = new StubHttpMessageHandler(_ => JsonResponse("""
        {
          "tag_name": "v1.0.0",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "ScreenSnap-Setup.exe",
              "browser_download_url": "https://github.com/artemii258/ScreenSnap/releases/download/v1.0.0/ScreenSnap-Setup.exe",
              "size": 100
            }
          ]
        }
        """));

        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 0, 0, 0));

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
        Assert.Null(result.Update);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_When404NoReleasesYet_ReturnsUpToDate()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 0, 0, 0));

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
        Assert.Null(result.ErrorMessage);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public async Task CheckForUpdatesAsync_WhenDraftOrPrereleaseOrNoInstallerAsset_ReturnsUpToDate(
        bool draft,
        bool prerelease,
        bool includeExe)
    {
        string assetsJson = includeExe
            ? """[{"name":"ScreenSnap-Setup.exe","browser_download_url":"https://github.com/artemii258/ScreenSnap/releases/download/v2.0.0/ScreenSnap-Setup.exe","size":100}]"""
            : """[{"name":"notes.txt","browser_download_url":"https://github.com/artemii258/ScreenSnap/releases/download/v2.0.0/notes.txt","size":10}]""";

        string draftLiteral = draft ? "true" : "false";
        string preLiteral = prerelease ? "true" : "false";
        var handler = new StubHttpMessageHandler(_ => JsonResponse($$"""
        {
          "tag_name": "v2.0.0",
          "draft": {{draftLiteral}},
          "prerelease": {{preLiteral}},
          "assets": {{assetsJson}}
        }
        """));

        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 0, 0, 0));

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
    }

    [Theory]
    [InlineData("http://github.com/artemii258/ScreenSnap/releases/download/v2.0.0/ScreenSnap-Setup.exe")]
    [InlineData("https://evil.example.com/ScreenSnap-Setup.exe")]
    public async Task CheckForUpdatesAsync_RejectsHttpOrUntrustedDownloadHost(string badUrl)
    {
        var handler = new StubHttpMessageHandler(_ => JsonResponse($$"""
        {
          "tag_name": "v2.0.0",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "ScreenSnap-Setup.exe",
              "browser_download_url": "{{badUrl}}",
              "size": 100
            }
          ]
        }
        """));

        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 0, 0, 0));

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.NotNull(result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_DownloadsReportsProgressAndValidatesSha256_AndDeletesOnMismatch()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapUpdateTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes("FAKE-INNO-SETUP-PAYLOAD-BYTES-FOR-VERIFICATION");
            string validHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            string wrongHash = new('a', 64);

            var handler = new StubHttpMessageHandler(req =>
            {
                if (req.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{validHash}  ScreenSnap-Setup.exe\n", Encoding.UTF8, "text/plain")
                    };
                }

                var content = new ByteArrayContent(payload);
                content.Headers.ContentLength = payload.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            });

            using var http = new HttpClient(handler);
            var service = new UpdateService(http, new Version(1, 0, 0, 0));

            var progressValues = new List<double>();
            var progress = new Progress<double>(p => progressValues.Add(p));

            // 1. Valid download via companion .sha256 file
            var validUpdate = new ReleaseUpdateInfo(
                new Version(1, 2, 0, 0),
                "v1.2.0",
                "notes",
                "https://github.com/artemii258/ScreenSnap/releases/tag/v1.2.0",
                "https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/ScreenSnap-Setup.exe",
                "ScreenSnap-Setup.exe",
                payload.Length,
                ExpectedSha256: null,
                Sha256FileUrl: "https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/ScreenSnap-Setup.exe.sha256");

            string downloadedPath = await service.DownloadAndVerifyInstallerAsync(validUpdate, progress, tempDir);
            Assert.True(File.Exists(downloadedPath));
            Assert.Equal(payload, await File.ReadAllBytesAsync(downloadedPath));

            // 2. Tampered expected SHA-256 throws InvalidDataException and cleans up downloaded file
            string badDir = Path.Combine(tempDir, "bad");
            Directory.CreateDirectory(badDir);
            var badUpdate = validUpdate with { ExpectedSha256 = wrongHash, Sha256FileUrl = null };

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                service.DownloadAndVerifyInstallerAsync(badUpdate, progress: null, customTempDir: badDir));

            Assert.Empty(Directory.GetFiles(badDir));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CheckForUpdatesAsync_WhenApiReturns403RateLimit_FallsBackToReleasesLatestRedirectAndReturnsUpdate()
    {
        // Case 1: explicit 302 Location redirect
        var handler302 = new StubHttpMessageHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            if (url == "https://github.com/artemii258/ScreenSnap/releases/latest")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/artemii258/ScreenSnap/releases/tag/v1.2.0");
                return redirect;
            }
            if (req.Method == HttpMethod.Head && url == "https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/ScreenSnap-Setup.exe")
            {
                var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
                ok.Content.Headers.ContentLength = 2581234;
                return ok;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using (var http = new HttpClient(handler302))
        {
            var service = new UpdateService(http, new Version(1, 0, 0, 0));
            UpdateCheckResult result = await service.CheckForUpdatesAsync();

            Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
            Assert.NotNull(result.Update);
            Assert.Equal(new Version(1, 2, 0, 0), result.Update!.Version);
            Assert.Equal("v1.2.0", result.Update.TagName);
            Assert.Equal("https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/ScreenSnap-Setup.exe", result.Update.InstallerDownloadUrl);
            Assert.Equal("https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/ScreenSnap-Setup.exe.sha256", result.Update.Sha256FileUrl);
            Assert.Equal(2581234, result.Update.InstallerSizeBytes);
        }

        // Case 2: HttpClient auto-followed redirect (200 OK with final RequestMessage.RequestUri)
        var handlerFollowed = new StubHttpMessageHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            if (url == "https://github.com/artemii258/ScreenSnap/releases/latest")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://github.com/artemii258/ScreenSnap/releases/tag/v1.3.0")
                };
            }
            if (req.Method == HttpMethod.Head && url == "https://github.com/artemii258/ScreenSnap/releases/download/v1.3.0/ScreenSnap-Setup.exe")
            {
                var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
                ok.Content.Headers.ContentLength = 123456;
                return ok;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using (var http = new HttpClient(handlerFollowed))
        {
            var service = new UpdateService(http, new Version(1, 0, 0, 0));
            UpdateCheckResult result = await service.CheckForUpdatesAsync();

            Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
            Assert.Equal(new Version(1, 3, 0, 0), result.Update!.Version);
            Assert.Equal(123456, result.Update.InstallerSizeBytes);
        }
    }

    [Theory]
    [InlineData("https://github.com/artemii258/ScreenSnap/releases/tag/v1.0.0")]
    [InlineData("https://github.com/artemii258/ScreenSnap/releases")]
    public async Task CheckForUpdatesAsync_WhenApiReturns429AndFallbackShowsSameVersionOrNoReleases_ReturnsUpToDate(string redirectLocation)
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.ToString().StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);

            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri(redirectLocation);
            return redirect;
        });

        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 0, 0, 0));

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
        Assert.Null(result.Update);
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_WhenSha256UnavailableOrFetchFails_ThrowsAndDeletesTempFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapUpdateMissingSha_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes("UNVERIFIED-INSTALLER-PAYLOAD");
            var handler = new StubHttpMessageHandler(req =>
            {
                if (req.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            });

            using var http = new HttpClient(handler);
            var service = new UpdateService(http, new Version(1, 0, 0, 0));

            var update = new ReleaseUpdateInfo(
                new Version(1, 2, 0, 0),
                "v1.2.0",
                "notes",
                "https://github.com/artemii258/ScreenSnap/releases/tag/v1.2.0",
                "https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/ScreenSnap-Setup.exe",
                "ScreenSnap-Setup.exe",
                payload.Length,
                ExpectedSha256: null,
                Sha256FileUrl: "https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/ScreenSnap-Setup.exe.sha256");

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                service.DownloadAndVerifyInstallerAsync(update, progress: null, customTempDir: tempDir));

            Assert.Empty(Directory.GetFiles(tempDir));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CleanupOldUpdateInstallers_RemovesStaleSetupAndPartFilesOnly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapCleanup_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string exeFile = Path.Combine(tempDir, "ScreenSnap-Setup-1.0.1.exe");
            string partFile = Path.Combine(tempDir, "ScreenSnap-Setup-1.0.2.exe.part");
            string unrelated = Path.Combine(tempDir, "unrelated.txt");
            File.WriteAllText(exeFile, "old");
            File.WriteAllText(partFile, "partial");
            File.WriteAllText(unrelated, "keep");

            UpdateService.CleanupOldUpdateInstallers(tempDir);

            Assert.False(File.Exists(exeFile));
            Assert.False(File.Exists(partFile));
            Assert.True(File.Exists(unrelated));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AppSettings_AutoCheckUpdates_DefaultsTrue_AndCloneAndSettingsServiceRoundTrip()
    {
        var defaults = new AppSettings();
        Assert.True(defaults.AutoCheckUpdates);

        var checkTime = new DateTime(2026, 12, 24, 10, 30, 0, DateTimeKind.Utc);
        defaults.AutoCheckUpdates = false;
        defaults.LastUpdateCheckUtc = checkTime;

        AppSettings clone = defaults.Clone();
        Assert.False(clone.AutoCheckUpdates);
        Assert.Equal(checkTime, clone.LastUpdateCheckUtc);

        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapUpdateSettings_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var svc = new SettingsService(Path.Combine(tempDir, "settings.json"));
            svc.Save(defaults);
            AppSettings loaded = svc.Load();
            Assert.False(loaded.AutoCheckUpdates);
            Assert.Equal(checkTime, loaded.LastUpdateCheckUtc);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
