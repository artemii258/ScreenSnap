using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ScreenSnap.Models;

namespace ScreenSnap.Services;

public sealed class UpdateService
{
    public const string DefaultRepositoryOwner = "artemii258";
    public const string DefaultRepositoryName = "ScreenSnap";

    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(5);

    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    private readonly HttpClient _httpClient;
    private readonly Version _currentVersion;
    private readonly string _owner;
    private readonly string _repo;

    public UpdateService(
        HttpClient? httpClient = null,
        Version? currentVersion = null,
        string owner = DefaultRepositoryOwner,
        string repo = DefaultRepositoryName)
    {
        _httpClient = httpClient ?? SharedHttpClient;
        _currentVersion = NormalizeVersion(currentVersion ?? GetCurrentAppVersion());
        _owner = owner;
        _repo = repo;
    }

    public Version CurrentVersion => _currentVersion;

    public static Version GetCurrentAppVersion()
    {
        Version? raw = typeof(UpdateService).Assembly.GetName().Version;
        return raw is null ? new Version(1, 0, 0, 0) : NormalizeVersion(raw);
    }

    public static Version NormalizeVersion(Version version) => new(
        Math.Max(0, version.Major),
        Math.Max(0, version.Minor),
        Math.Max(0, version.Build),
        Math.Max(0, version.Revision));

    public static string FormatVersion(Version version)
    {
        Version n = NormalizeVersion(version);
        return n.Revision > 0
            ? $"{n.Major}.{n.Minor}.{n.Build}.{n.Revision}"
            : $"{n.Major}.{n.Minor}.{n.Build}";
    }

    public static bool TryParseNormalizedVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string cleaned = raw.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
            cleaned = cleaned[1..];

        int suffixIdx = cleaned.IndexOfAny(new[] { '-', '+' });
        if (suffixIdx >= 0)
            cleaned = cleaned[..suffixIdx];

        if (!Version.TryParse(cleaned, out Version? parsed) || parsed is null)
            return false;

        version = NormalizeVersion(parsed);
        return true;
    }

    public static bool IsTrustedDownloadUri(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            return false;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        string host = uri.Host;
        return string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase)
               || string.Equals(host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
               || string.Equals(host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    public static ProcessStartInfo CreateSilentUpdateProcessStartInfo(string installerPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installerPath);
        return new ProcessStartInfo(
            installerPath,
            "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /relaunch=1")
        {
            UseShellExecute = true
        };
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(MetadataTimeout);
        CancellationToken reqCt = timeoutCts.Token;

        string apiUrl = $"https://api.github.com/repos/{_owner}/{_repo}/releases/latest";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ScreenSnap", FormatVersion(_currentVersion)));

            using HttpResponseMessage response = await _httpClient.SendAsync(request, reqCt).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
            }

            if (response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return await CheckViaReleasesRedirectFallbackAsync(reqCt).ConfigureAwait(false);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Failed,
                    ErrorMessage: $"Сервер обновлений вернул код {(int)response.StatusCode}.");
            }

            string json = await response.Content.ReadAsStringAsync(reqCt).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            if (GetBoolProperty(root, "draft") || GetBoolProperty(root, "prerelease"))
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
            }

            string? tagName = GetStringProperty(root, "tag_name");
            if (!TryParseNormalizedVersion(tagName, out Version latestVersion))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Failed,
                    ErrorMessage: "Не удалось распознать номер версии последнего релиза.");
            }

            if (latestVersion <= _currentVersion)
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
            }

            if (!root.TryGetProperty("assets", out JsonElement assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
            }

            JsonElement? chosenInstaller = null;
            string? sha256FileUrl = null;

            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? name = GetStringProperty(asset, "name");
                string? url = GetStringProperty(asset, "browser_download_url");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                    continue;

                if (string.Equals(name, "ScreenSnap-Setup.exe.sha256", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    if (IsTrustedDownloadUri(url))
                    {
                        sha256FileUrl ??= url;
                    }
                    continue;
                }

                if (string.Equals(name, "ScreenSnap-Setup.exe", StringComparison.OrdinalIgnoreCase))
                {
                    chosenInstaller = asset;
                }
                else if (chosenInstaller is null && name.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase))
                {
                    chosenInstaller = asset;
                }
                else if (chosenInstaller is null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    chosenInstaller = asset;
                }
            }

            if (chosenInstaller is null)
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
            }

            string installerName = GetStringProperty(chosenInstaller.Value, "name") ?? "ScreenSnap-Setup.exe";
            string? installerUrl = GetStringProperty(chosenInstaller.Value, "browser_download_url");
            if (!IsTrustedDownloadUri(installerUrl))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Failed,
                    ErrorMessage: "Ссылка на загрузку установщика отклонена из соображений безопасности.");
            }

            long sizeBytes = chosenInstaller.Value.TryGetProperty("size", out JsonElement sizeEl)
                             && sizeEl.TryGetInt64(out long s)
                ? s
                : 0;

            string? expectedSha256 = ExtractSha256FromDigest(GetStringProperty(chosenInstaller.Value, "digest"));
            string releaseNotes = GetStringProperty(root, "body")?.Trim() ?? string.Empty;
            string releasePageUrl = GetStringProperty(root, "html_url")
                                    ?? $"https://github.com/{_owner}/{_repo}/releases/latest";

            var info = new ReleaseUpdateInfo(
                Version: latestVersion,
                TagName: tagName!,
                ReleaseNotes: releaseNotes,
                ReleasePageUrl: releasePageUrl,
                InstallerDownloadUrl: installerUrl!,
                InstallerFileName: installerName,
                InstallerSizeBytes: sizeBytes,
                ExpectedSha256: expectedSha256,
                Sha256FileUrl: sha256FileUrl);

            return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, Update: info);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, ErrorMessage: ex.Message);
        }
    }

    private async Task<UpdateCheckResult> CheckViaReleasesRedirectFallbackAsync(CancellationToken ct)
    {
        var latestUri = new Uri($"https://github.com/{_owner}/{_repo}/releases/latest");
        using var request = new HttpRequestMessage(HttpMethod.Get, latestUri);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ScreenSnap", FormatVersion(_currentVersion)));

        using HttpResponseMessage response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
        }

        Uri? targetUri = response.Headers.Location is not null
            ? (response.Headers.Location.IsAbsoluteUri ? response.Headers.Location : new Uri(latestUri, response.Headers.Location))
            : response.RequestMessage?.RequestUri;

        if (targetUri is null || !IsTrustedDownloadUri(targetUri.ToString()))
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                ErrorMessage: "Не удалось получить ссылку на последний релиз GitHub.");
        }

        const string marker = "/releases/tag/";
        string path = targetUri.AbsolutePath;
        int idx = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            // Redirected to /releases (no releases published yet)
            return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
        }

        string tagName = Uri.UnescapeDataString(path[(idx + marker.Length)..].TrimEnd('/'));
        if (!TryParseNormalizedVersion(tagName, out Version latestVersion))
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                ErrorMessage: "Не удалось распознать номер версии последнего релиза.");
        }

        if (latestVersion <= _currentVersion)
        {
            return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
        }

        string escapedTag = Uri.EscapeDataString(tagName);
        string installerUrl = $"https://github.com/{_owner}/{_repo}/releases/download/{escapedTag}/ScreenSnap-Setup.exe";
        string sha256Url = $"https://github.com/{_owner}/{_repo}/releases/download/{escapedTag}/ScreenSnap-Setup.exe.sha256";
        string releasePageUrl = $"https://github.com/{_owner}/{_repo}/releases/tag/{escapedTag}";

        using var headRequest = new HttpRequestMessage(HttpMethod.Head, installerUrl);
        headRequest.Headers.UserAgent.Add(new ProductInfoHeaderValue("ScreenSnap", FormatVersion(_currentVersion)));

        using HttpResponseMessage headResponse = await _httpClient
            .SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (headResponse.StatusCode == HttpStatusCode.NotFound)
        {
            return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
        }

        if (!headResponse.IsSuccessStatusCode)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                ErrorMessage: $"Не удалось проверить файл обновления (код {(int)headResponse.StatusCode}).");
        }

        long sizeBytes = headResponse.Content.Headers.ContentLength ?? 0;
        var info = new ReleaseUpdateInfo(
            Version: latestVersion,
            TagName: tagName,
            ReleaseNotes: string.Empty,
            ReleasePageUrl: releasePageUrl,
            InstallerDownloadUrl: installerUrl,
            InstallerFileName: "ScreenSnap-Setup.exe",
            InstallerSizeBytes: sizeBytes,
            ExpectedSha256: null,
            Sha256FileUrl: sha256Url);

        return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, Update: info);
    }

    public async Task<string> DownloadAndVerifyInstallerAsync(
        ReleaseUpdateInfo update,
        IProgress<double>? progress = null,
        string? customTempDir = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (!IsTrustedDownloadUri(update.InstallerDownloadUrl))
        {
            throw new InvalidOperationException("Недопустимый адрес загрузки установщика.");
        }

        string? expectedSha256 = NormalizeHexSha256(update.ExpectedSha256);
        if (expectedSha256 is null && IsTrustedDownloadUri(update.Sha256FileUrl))
        {
            using var shaCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            shaCts.CancelAfter(MetadataTimeout);
            expectedSha256 = await FetchExpectedSha256Async(update.Sha256FileUrl!, update.InstallerFileName, shaCts.Token)
                .ConfigureAwait(false);
        }

        if (expectedSha256 is null)
        {
            throw new InvalidDataException("Не удалось получить контрольную сумму (SHA-256) для проверки обновления.");
        }

        string targetDir = string.IsNullOrWhiteSpace(customTempDir)
            ? Path.Combine(Path.GetTempPath(), "ScreenSnapUpdates")
            : customTempDir;
        Directory.CreateDirectory(targetDir);

        string safeFileName = $"ScreenSnap-Setup-{FormatVersion(update.Version)}.exe";
        string finalPath = Path.Combine(targetDir, safeFileName);
        string partPath = finalPath + ".part";

        using var downloadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        downloadCts.CancelAfter(DownloadTimeout);
        CancellationToken dlCt = downloadCts.Token;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, update.InstallerDownloadUrl);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ScreenSnap", FormatVersion(_currentVersion)));

            using HttpResponseMessage response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, dlCt)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long totalBytes = response.Content.Headers.ContentLength ?? update.InstallerSizeBytes;
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            await using (Stream remoteStream = await response.Content.ReadAsStreamAsync(dlCt).ConfigureAwait(false))
            await using (var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long totalRead = 0;
                int bytesRead;

                while ((bytesRead = await remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length), dlCt).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), dlCt).ConfigureAwait(false);
                    hasher.AppendData(buffer, 0, bytesRead);
                    totalRead += bytesRead;

                    if (totalBytes > 0)
                    {
                        progress?.Report(Math.Clamp((double)totalRead / totalBytes, 0.0, 1.0));
                    }
                }
            }

            string actualSha256 = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(partPath);
                throw new InvalidDataException("Контрольная сумма установщика (SHA-256) не совпала.");
            }

            progress?.Report(1.0);
            File.Move(partPath, finalPath, overwrite: true);
            return finalPath;
        }
        catch
        {
            TryDeleteFile(partPath);
            throw;
        }
    }

    public static void CleanupOldUpdateInstallers(string? customTempDir = null)
    {
        try
        {
            string targetDir = string.IsNullOrWhiteSpace(customTempDir)
                ? Path.Combine(Path.GetTempPath(), "ScreenSnapUpdates")
                : customTempDir;
            if (!Directory.Exists(targetDir))
                return;

            foreach (string pattern in new[] { "ScreenSnap-Setup-*.exe", "ScreenSnap-Setup-*.part" })
            {
                foreach (string file in Directory.GetFiles(targetDir, pattern))
                {
                    TryDeleteFile(file);
                }
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    private async Task<string?> FetchExpectedSha256Async(string shaUrl, string installerFileName, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, shaUrl);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ScreenSnap", FormatVersion(_currentVersion)));

            using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string? fallback = null;

            foreach (string line in lines)
            {
                string[] parts = line.Split(new[] { ' ', '\t', '*' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;

                string? candidate = NormalizeHexSha256(parts[0]);
                if (candidate is null) continue;

                fallback ??= candidate;
                if (parts.Length > 1 && string.Equals(Path.GetFileName(parts[^1]), installerFileName, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }

            return fallback;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static HttpClient CreateDefaultHttpClient() => new()
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private static bool GetBoolProperty(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.True;

    private static string? GetStringProperty(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    private static string? ExtractSha256FromDigest(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest))
            return null;

        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        return NormalizeHexSha256(digest[prefix.Length..]);
    }

    private static string? NormalizeHexSha256(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string trimmed = raw.Trim().ToLowerInvariant();
        if (trimmed.Length != 64 || !trimmed.All(Uri.IsHexDigit))
            return null;

        return trimmed;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup errors
        }
    }
}
