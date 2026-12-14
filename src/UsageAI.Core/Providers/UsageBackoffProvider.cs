using System.Text.Json;

namespace UsageAI.Providers;

/// <summary>Limits usage-metadata requests, including manual refreshes and restarts after a 429.</summary>
public sealed class UsageBackoffProvider : IUsageProvider
{
    private readonly IUsageProvider _inner;
    private readonly TimeProvider _clock;
    private readonly string? _statePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _retryAt;
    private DateTimeOffset _nextPoll;
    private int _failures;
    private ProviderSnapshot? _last;
    public string Id => _inner.Id;
    public string DisplayName => _inner.DisplayName;

    public UsageBackoffProvider(IUsageProvider inner, string? statePath = null, TimeProvider? clock = null)
    {
        _inner = inner;
        _clock = clock ?? TimeProvider.System;
        _statePath = statePath;
        if (statePath is null) return;
        try
        {
            if (new FileInfo(statePath).Length > 4096) return;
            var state = JsonSerializer.Deserialize<Cooldown>(File.ReadAllText(statePath));
            if (state is { Failures: > 0 and <= 6 })
            {
                _retryAt = state.RetryAt;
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
                _failures = Math.Min(_failures + 1, 6);
                // A zero/missing Retry-After must not produce a tight retry loop.
                // The local fallback grows 5 -> 10 -> 20 -> 30 minutes; a longer
                // server-specified delay always wins (it is never capped at 30).
                var delay = TimeSpan.FromMinutes(Math.Min(30, 5 * Math.Pow(2, _failures - 1)));
                if (result.RetryAfter is { } server && server > delay) delay = server;
                _retryAt = delay >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay;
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
            _nextPoll = now.AddMinutes(5);
            _last = result;
            return result;
        }
        finally { _gate.Release(); }
    }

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
