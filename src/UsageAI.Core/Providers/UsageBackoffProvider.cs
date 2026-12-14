using System.Text.Json;

namespace UsageAI.Providers;

/// <summary>
/// Paces the requests another provider makes. It enforces a minimum interval
/// between usage queries and, after an HTTP 429, a growing wait that manual
/// refreshes cannot bypass and that survives a restart of the app.
/// </summary>
public sealed class UsageBackoffProvider : IUsageProvider
{
    /// <summary>
    /// Upper bound for any wait, so a bogus <c>Retry-After</c> or a state
    /// file written while the system clock was wrong cannot park a provider
    /// for good.
    /// </summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromHours(24);

    private const int MaxFailures = 6;
    // Shorter than the app's 60-second poll, so the poll after an error always retries.
    private static readonly TimeSpan ErrorRetryInterval = TimeSpan.FromSeconds(30);

    private readonly IUsageProvider _inner;
    private readonly TimeSpan _minimumInterval;
    private readonly TimeProvider _clock;
    private readonly string? _statePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _retryAt;
    private DateTimeOffset _nextPoll;
    private int _failures;
    private ProviderSnapshot? _last;

    public string Id => _inner.Id;
    public string DisplayName => _inner.DisplayName;

    /// <param name="inner">The provider that actually asks for usage.</param>
    /// <param name="minimumInterval">
    /// How long a good reading is reused before asking again. Zero asks on every poll.
    /// </param>
    /// <param name="statePath">Where the post-429 wait is remembered across restarts, if anywhere.</param>
    /// <param name="clock">Time source; the system clock unless a test replaces it.</param>
    public UsageBackoffProvider(IUsageProvider inner, TimeSpan minimumInterval, string? statePath = null,
        TimeProvider? clock = null)
    {
        _inner = inner;
        _minimumInterval = minimumInterval;
        _clock = clock ?? TimeProvider.System;
        _statePath = statePath;
        if (statePath is null) return;
        try
        {
            if (new FileInfo(statePath).Length > 4096) return;
            var state = JsonSerializer.Deserialize<Cooldown>(File.ReadAllText(statePath));
            if (state is { Failures: > 0 and <= MaxFailures })
            {
                var latest = _clock.GetUtcNow() + MaxDelay;
                _retryAt = state.RetryAt < latest ? state.RetryAt : latest;
                _failures = state.Failures;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public async Task<ProviderSnapshot> FetchSnapshotAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _clock.GetUtcNow();
            if (now < _retryAt) return Limited(now);
            if (_last is not null && now < _nextPoll) return _last;
            var result = await _inner.FetchSnapshotAsync(cancellationToken).ConfigureAwait(false);
            now = _clock.GetUtcNow();
            if (result.Status == ProviderStatus.RateLimited)
            {
                _failures = Math.Min(_failures + 1, MaxFailures);
                // A zero/missing Retry-After must not produce a tight retry loop.
                // The local fallback grows 5 -> 10 -> 20 -> 30 minutes; a longer
                // server-specified delay wins, up to MaxDelay.
                var delay = TimeSpan.FromMinutes(Math.Min(30, 5 * Math.Pow(2, _failures - 1)));
                if (result.RetryAfter is { } server && server > delay) delay = server;
                if (delay > MaxDelay) delay = MaxDelay;
                _retryAt = now + delay;
                Persist();
                _last = Limited(now);
                return _last;
            }
            if (_failures != 0)
            {
                _retryAt = DateTimeOffset.MinValue;
                // Transient network errors do not erase the backoff history.
                if (result.Status is ProviderStatus.Ok or ProviderStatus.NothingMetered or ProviderStatus.NeedsAuth or ProviderStatus.CredentialExpired)
                    _failures = 0;
                Persist();
            }
            _nextPoll = now + ReuseFor(result.Status);
            _last = result;
            return result;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// How long a result stands before the inner provider is asked again.
    /// An expired local token never reached the server, so it is rechecked
    /// on every poll and shows up as soon as its tool renews it. An error is
    /// retried on the next poll instead of being shown for the whole interval.
    /// </summary>
    private TimeSpan ReuseFor(ProviderStatus status) => status switch
    {
        ProviderStatus.CredentialExpired => TimeSpan.Zero,
        ProviderStatus.Error => _minimumInterval < ErrorRetryInterval ? _minimumInterval : ErrorRetryInterval,
        _ => _minimumInterval,
    };

    private ProviderSnapshot Limited(DateTimeOffset now) =>
        ProviderSnapshot.Limited(Id, DisplayName, _retryAt - now) with { NextAttemptAt = _retryAt };

    private void Persist()
    {
        if (_statePath is null) return;
        var temporary = _statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_statePath))!);
            // This file contains only a deadline and count, never credentials or usage.
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Cooldown(_retryAt, _failures)));
            File.Move(temporary, _statePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed record Cooldown(DateTimeOffset RetryAt, int Failures);
}
