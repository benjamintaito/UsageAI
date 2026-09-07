namespace UsageAI.Providers;

/// <summary>
/// What happened the last time a provider was asked for its usage.
/// Mirrors codenotch's philosophy: a failure becomes a visible, honest status
/// rather than a fabricated number.
/// </summary>
public enum ProviderStatus
{
    Ok,
    NeedsAuth,
    CredentialExpired,
    RateLimited,
    NothingMetered,
    Error,
}

/// <summary>
/// One rate-limit window (e.g. "current session", "weekly").
/// Either <see cref="UsedFraction"/> (a real percentage) or <see cref="UsedCount"/>
/// (a plain count with no published limit) is set, never both.
/// </summary>
public sealed record LimitWindow(
    string Id,
    string Label,
    double? UsedFraction,
    DateTimeOffset? ResetsAt,
    int? UsedCount = null);

/// <summary>
/// One provider's reading as of one fetch attempt.
/// </summary>
public sealed record ProviderSnapshot(
    string Id,
    string DisplayName,
    ProviderStatus Status,
    IReadOnlyList<LimitWindow> Windows,
    string? HeadlineId = null,
    string? Message = null,
    TimeSpan? RetryAfter = null)
{
    public DateTimeOffset FetchedAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset? NextAttemptAt { get; init; }

    public static ProviderSnapshot NeedsAuth(string id, string displayName, string message) =>
        new(id, displayName, ProviderStatus.NeedsAuth, Array.Empty<LimitWindow>(), Message: message);

    public static ProviderSnapshot Failed(string id, string displayName, string message) =>
        new(id, displayName, ProviderStatus.Error, Array.Empty<LimitWindow>(), Message: message);

    public static ProviderSnapshot Expired(string id, string displayName, string message) =>
        new(id, displayName, ProviderStatus.CredentialExpired, Array.Empty<LimitWindow>(), Message: message);

    public static ProviderSnapshot Limited(string id, string displayName, TimeSpan retryAfter) =>
        new(id, displayName, ProviderStatus.RateLimited, Array.Empty<LimitWindow>(),
            Message: "La consulta de uso recibió un límite de solicitudes (429). No confirma que hayas agotado tu cuota.", RetryAfter: retryAfter);
}
