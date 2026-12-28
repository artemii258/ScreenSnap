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
            Assert.True(result.UsedFallback);
            Assert.NotEqual(default, result.CheckedAtUtc);
            Assert.NotNull(result.Update);
            Assert.Equal(new Version(1, 2, 0, 0), result.Update!.Version);
            Assert.Equal("v1.2.0", result.Update.TagName);
            Assert.Equal("https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/ScreenSnap-Setup.exe", result.Update.InstallerDownloadUrl);
            Assert.Equal("https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/SHA256SUMS.txt", result.Update.Sha256FileUrl);
            Assert.Equal("https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/ScreenSnap-Setup.exe.sha256", result.Update.FallbackSha256FileUrl);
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
        defaults.AutoInstallUpdates = false;
        defaults.LastUpdateCheckUtc = checkTime;
        defaults.LastNotifiedUpdateVersion = "1.0.4";
        defaults.LastUpdateToastUtc = checkTime.AddMinutes(5);
        defaults.UpdateSnoozeUntilUtc = checkTime.AddHours(2);
        defaults.UpdateRemindCount = 3;

        AppSettings clone = defaults.Clone();
        Assert.False(clone.AutoCheckUpdates);
        Assert.False(clone.AutoInstallUpdates);
        Assert.Equal(checkTime, clone.LastUpdateCheckUtc);
        Assert.Equal("1.0.4", clone.LastNotifiedUpdateVersion);
        Assert.Equal(checkTime.AddMinutes(5), clone.LastUpdateToastUtc);
        Assert.Equal(checkTime.AddHours(2), clone.UpdateSnoozeUntilUtc);
        Assert.Equal(3, clone.UpdateRemindCount);

        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapUpdateSettings_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var svc = new SettingsService(Path.Combine(tempDir, "settings.json"));
            svc.Save(defaults);
            AppSettings loaded = svc.Load();
            Assert.False(loaded.AutoCheckUpdates);
            Assert.False(loaded.AutoInstallUpdates);
            Assert.Equal(checkTime, loaded.LastUpdateCheckUtc);
            Assert.Equal("1.0.4", loaded.LastNotifiedUpdateVersion);
            Assert.Equal(checkTime.AddMinutes(5), loaded.LastUpdateToastUtc);
            Assert.Equal(checkTime.AddHours(2), loaded.UpdateSnoozeUntilUtc);
            Assert.Equal(3, loaded.UpdateRemindCount);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("502")]
    [InlineData("503")]
    [InlineData("network")]
    public async Task CheckForUpdatesAsync_WhenApiReturns5xxOrNetworkError_FallsBackAndPrefersSha256Sums(string mode)
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase))
            {
                if (mode == "network")
                    throw new HttpRequestException("Simulated network failure");
                return new HttpResponseMessage((HttpStatusCode)int.Parse(mode));
            }
            if (url == "https://github.com/artemii258/ScreenSnap/releases/latest")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/artemii258/ScreenSnap/releases/tag/v1.4.0");
                return redirect;
            }
            if (req.Method == HttpMethod.Head && url == "https://github.com/artemii258/ScreenSnap/releases/download/v1.4.0/ScreenSnap-Setup.exe")
            {
                var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
                ok.Content.Headers.ContentLength = 2600000;
                return ok;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 0, 3, 0));

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.True(result.UsedFallback);
        Assert.NotNull(result.Update);
        Assert.Equal("https://github.com/artemii258/ScreenSnap/releases/download/v1.4.0/SHA256SUMS.txt", result.Update!.Sha256FileUrl);
        Assert.Equal("https://github.com/artemii258/ScreenSnap/releases/download/v1.4.0/ScreenSnap-Setup.exe.sha256", result.Update.FallbackSha256FileUrl);

        string statusText = UpdateService.FormatCheckStatusText(result, new Version(1, 0, 3, 0));
        Assert.Contains("резервный канал", statusText);
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_WhenSha256SumsMissing_FallsBackToLegacySha256File()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapShaFallback_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes("LEGACY-RELEASE-PAYLOAD");
            string validHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            var handler = new StubHttpMessageHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                if (url.EndsWith("ScreenSnap-Setup.exe.sha256", StringComparison.OrdinalIgnoreCase))
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{validHash}  ScreenSnap-Setup.exe\n", Encoding.UTF8, "text/plain")
                    };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            });

            using var http = new HttpClient(handler);
            var service = new UpdateService(http, new Version(1, 0, 3, 0));
            var update = new ReleaseUpdateInfo(
                new Version(1, 0, 4, 0),
                "v1.0.4",
                "notes",
                "https://github.com/artemii258/ScreenSnap/releases/tag/v1.0.4",
                "https://github.com/artemii258/ScreenSnap/releases/download/v1.0.4/ScreenSnap-Setup.exe",
                "ScreenSnap-Setup.exe",
                payload.Length,
                ExpectedSha256: null,
                Sha256FileUrl: "https://github.com/artemii258/ScreenSnap/releases/download/v1.0.4/SHA256SUMS.txt",
                FallbackSha256FileUrl: "https://github.com/artemii258/ScreenSnap/releases/download/v1.0.4/ScreenSnap-Setup.exe.sha256");

            string path = await service.DownloadAndVerifyInstallerAsync(update, progress: null, customTempDir: tempDir);
            Assert.True(File.Exists(path));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task TryGetVerifiedPreparedInstallerAsync_ReturnsValidPath_AndDeletesCorruptedFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapPrepared_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes("GOOD-INSTALLER-DATA");
            string validHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            string installerPath = Path.Combine(tempDir, "ScreenSnap-Setup-1.0.4.exe");
            await File.WriteAllBytesAsync(installerPath, payload);

            var update = new ReleaseUpdateInfo(
                new Version(1, 0, 4, 0),
                "v1.0.4",
                "notes",
                "https://github.com/artemii258/ScreenSnap/releases/tag/v1.0.4",
                "https://github.com/artemii258/ScreenSnap/releases/download/v1.0.4/ScreenSnap-Setup.exe",
                "ScreenSnap-Setup.exe",
                payload.Length,
                ExpectedSha256: validHash,
                Sha256FileUrl: null);

            using var http = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
            var service = new UpdateService(http, new Version(1, 0, 3, 0));

            string? verified = await service.TryGetVerifiedPreparedInstallerAsync(update, tempDir);
            Assert.Equal(installerPath, verified);

            // Corrupt file -> returns null and deletes file
            await File.WriteAllBytesAsync(installerPath, Encoding.UTF8.GetBytes("CORRUPTED"));
            string? corruptedResult = await service.TryGetVerifiedPreparedInstallerAsync(update, tempDir);
            Assert.Null(corruptedResult);
            Assert.False(File.Exists(installerPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CleanupOldUpdateInstallers_RespectsMinAge()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapCleanupAge_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string oldFile = Path.Combine(tempDir, "ScreenSnap-Setup-1.0.1.exe");
            string freshFile = Path.Combine(tempDir, "ScreenSnap-Setup-1.0.4.exe");
            File.WriteAllText(oldFile, "old");
            File.WriteAllText(freshFile, "fresh");
            File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddHours(-2));
            File.SetLastWriteTimeUtc(freshFile, DateTime.UtcNow.AddMinutes(-10));

            UpdateService.CleanupOldUpdateInstallers(tempDir, minAge: TimeSpan.FromHours(1));

            Assert.False(File.Exists(oldFile));
            Assert.True(File.Exists(freshFile));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ShouldShowUpdateReminder_EnforcesSnoozeStartupCadenceAndVersionReset()
    {
        var baseTime = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
        var v104 = new Version(1, 0, 4, 0);
        var v105 = new Version(1, 0, 5, 0);
        var settings = new AppSettings();

        // First startup shows immediately
        Assert.True(UpdateService.ShouldShowUpdateReminder(settings, v104, baseTime, isStartup: true));
        UpdateService.RecordReminderShown(settings, v104, baseTime);
        Assert.Equal("1.0.4", settings.LastNotifiedUpdateVersion);
        Assert.Equal(1, settings.UpdateRemindCount);

        // Background < 2h -> suppressed; at 2h -> allowed
        Assert.False(UpdateService.ShouldShowUpdateReminder(settings, v104, baseTime.AddMinutes(90), isStartup: false));
        Assert.True(UpdateService.ShouldShowUpdateReminder(settings, v104, baseTime.AddHours(2), isStartup: false));
        UpdateService.RecordReminderShown(settings, v104, baseTime.AddHours(2));
        Assert.Equal(2, settings.UpdateRemindCount);

        // 3rd reminder after 2h
        Assert.True(UpdateService.ShouldShowUpdateReminder(settings, v104, baseTime.AddHours(4), isStartup: false));
        UpdateService.RecordReminderShown(settings, v104, baseTime.AddHours(4));
        Assert.Equal(3, settings.UpdateRemindCount);

        // After 3 reminders, cadence slows to 6h
        Assert.False(UpdateService.ShouldShowUpdateReminder(settings, v104, baseTime.AddHours(6), isStartup: false));
        Assert.False(UpdateService.ShouldShowUpdateReminder(settings, v104, baseTime.AddHours(9).AddMinutes(59), isStartup: false));
        Assert.True(UpdateService.ShouldShowUpdateReminder(settings, v104, baseTime.AddHours(10), isStartup: false));

        // Startup shows again unless snoozed
        Assert.True(UpdateService.ShouldShowUpdateReminder(settings, v104, baseTime.AddHours(5), isStartup: true));
        settings.UpdateSnoozeUntilUtc = baseTime.AddHours(7);
        Assert.False(UpdateService.ShouldShowUpdateReminder(settings, v104, baseTime.AddHours(6), isStartup: true));
        Assert.False(UpdateService.ShouldShowUpdateReminder(settings, v104, baseTime.AddHours(6), isStartup: false));

        // Newer version resets snooze and remind counter
        Assert.True(UpdateService.ShouldShowUpdateReminder(settings, v105, baseTime.AddHours(6), isStartup: false));
        UpdateService.RecordReminderShown(settings, v105, baseTime.AddHours(6));
        Assert.Equal("1.0.5", settings.LastNotifiedUpdateVersion);
        Assert.Equal(1, settings.UpdateRemindCount);
        Assert.Null(settings.UpdateSnoozeUntilUtc);
    }

    [Fact]
    public void CreateSilentUpdateProcessStartInfo_FormatsFlagsForAllThreeScenarios()
    {
        var normal = UpdateService.CreateSilentUpdateProcessStartInfo(@"C:\temp\setup.exe", relaunch: true, minimized: false);
        Assert.Equal("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=1", normal.Arguments);

        var onExit = UpdateService.CreateSilentUpdateProcessStartInfo(@"C:\temp\setup.exe", relaunch: false, minimized: false);
        Assert.Equal("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=0", onExit.Arguments);

        var bgIdle = UpdateService.CreateSilentUpdateProcessStartInfo(@"C:\temp\setup.exe", relaunch: true, minimized: true);
        Assert.Equal("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=1 /MINIMIZED=1", bgIdle.Arguments);

        var onExitIgnoreMin = UpdateService.CreateSilentUpdateProcessStartInfo(@"C:\temp\setup.exe", relaunch: false, minimized: true);
        Assert.Equal("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=0", onExitIgnoreMin.Arguments);
    }

    [Fact]
    public void AppSettings_NewAutoUpdateDefaults_AreExpected()
    {
        var s = new AppSettings();
        Assert.True(s.AutoInstallUpdates);
        Assert.Equal(string.Empty, s.LastNotifiedUpdateVersion);
        Assert.Null(s.LastUpdateToastUtc);
        Assert.Null(s.UpdateSnoozeUntilUtc);
        Assert.Equal(0, s.UpdateRemindCount);
    }
}
