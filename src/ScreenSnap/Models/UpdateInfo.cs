using System;

namespace ScreenSnap.Models;

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Failed
}

public sealed record ReleaseUpdateInfo(
    Version Version,
    string TagName,
    string ReleaseNotes,
    string ReleasePageUrl,
    string InstallerDownloadUrl,
    string InstallerFileName,
    long InstallerSizeBytes,
    string? ExpectedSha256,
    string? Sha256FileUrl,
    string? FallbackSha256FileUrl = null);

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    ReleaseUpdateInfo? Update = null,
    string? ErrorMessage = null,
    bool UsedFallback = false,
    DateTime CheckedAtUtc = default);
