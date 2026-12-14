using UsageAI.Providers;

namespace UsageAI.Tests;

public sealed class UsageBackoffProviderTests : IDisposable
{
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);

    private readonly TempDirectory _state = new();
    private readonly FakeClock _clock = new();
    private readonly FakeProvider _inner = new();
    private readonly string _path;

    public UsageBackoffProviderTests() => _path = Path.Combine(_state.Path, "cooldown.json");

    public void Dispose() => _state.Dispose();

    private UsageBackoffProvider Wrapper(TimeSpan? minimumInterval = null) =>
        new(_inner, minimumInterval ?? FiveMinutes, _path, _clock);

    private static Task<ProviderSnapshot> Fetch(UsageBackoffProvider wrapper) =>
        wrapper.FetchSnapshotAsync(CancellationToken.None);

    [Fact]
    public async Task Rate_limit_without_retry_after_still_waits_five_minutes()
    {
        var wrapper = Wrapper();
        _inner.Response = _inner.Limited(TimeSpan.Zero);

        var first = await Fetch(wrapper);

        Assert.Equal(ProviderStatus.RateLimited, first.Status);
        Assert.Equal(_clock.Now.AddMinutes(5), first.NextAttemptAt);
        Assert.Equal(1, _inner.Calls);
    }

    [Fact]
    public async Task Manual_refreshes_cannot_bypass_the_cooldown()
    {
        var wrapper = Wrapper();
        _inner.Response = _inner.Limited(TimeSpan.Zero);
        await Fetch(wrapper);

        for (var i = 0; i < 10; i++) await Fetch(wrapper);
        _clock.AdvanceMinutes(1);
        var later = await Fetch(wrapper);

        Assert.Equal(1, _inner.Calls);
        Assert.Equal(TimeSpan.FromMinutes(4), later.RetryAfter);
    }

    [Fact]
    public async Task Cooldown_survives_a_restart()
    {
        _inner.Response = _inner.Limited(TimeSpan.Zero);
        await Fetch(Wrapper());

        var restarted = Wrapper();
        var snapshot = await Fetch(restarted);

        Assert.Equal(ProviderStatus.RateLimited, snapshot.Status);
        Assert.Equal(1, _inner.Calls);
    }

    [Fact]
    public async Task Repeated_rate_limits_wait_5_10_20_then_30_minutes()
    {
        var wrapper = Wrapper();
        _inner.Response = _inner.Limited(TimeSpan.Zero);

        foreach (var expected in new[] { 5, 10, 20, 30, 30, 30, 30 })
        {
            var snapshot = await Fetch(wrapper);
            Assert.Equal(_clock.Now.AddMinutes(expected), snapshot.NextAttemptAt);
            _clock.AdvanceMinutes(expected);
        }
    }

    [Fact]
    public async Task Longer_server_delay_wins_over_the_local_fallback()
    {
        var wrapper = Wrapper();
        _inner.Response = _inner.Limited(TimeSpan.FromHours(2));

        var snapshot = await Fetch(wrapper);

        Assert.Equal(_clock.Now.AddHours(2), snapshot.NextAttemptAt);
    }

    [Fact]
    public async Task Absurd_server_delay_is_capped()
    {
        var wrapper = Wrapper();
        _inner.Response = _inner.Limited(TimeSpan.MaxValue);

        var snapshot = await Fetch(wrapper);

        Assert.Equal(_clock.Now + UsageBackoffProvider.MaxDelay, snapshot.NextAttemptAt);
    }

    [Fact]
    public async Task Retry_after_in_the_past_does_not_cause_a_rapid_retry()
    {
        var wrapper = Wrapper();
        _inner.Response = _inner.Limited(TimeSpan.FromSeconds(-10));

        var snapshot = await Fetch(wrapper);

        Assert.Equal(_clock.Now.AddMinutes(5), snapshot.NextAttemptAt);
    }

    [Fact]
    public async Task Success_restores_the_reading_and_resets_the_fallback()
    {
        var wrapper = Wrapper();
        _inner.Response = _inner.Limited(TimeSpan.Zero);
        await Fetch(wrapper);
        _clock.AdvanceMinutes(5);
        await Fetch(wrapper);
        _clock.AdvanceMinutes(10);

        _inner.Response = _inner.Ok();
        var ok = await Fetch(wrapper);
        _clock.AdvanceMinutes(5);
        _inner.Response = _inner.Limited(TimeSpan.Zero);
        var limitedAgain = await Fetch(wrapper);

        Assert.Equal(ProviderStatus.Ok, ok.Status);
        Assert.Null(ok.NextAttemptAt);
        Assert.Equal(_clock.Now.AddMinutes(5), limitedAgain.NextAttemptAt);
    }

    [Fact]
    public async Task Good_reading_is_reused_for_the_minimum_interval()
    {
        var wrapper = Wrapper();
        _inner.Response = _inner.Ok();
        var first = await Fetch(wrapper);

        _clock.AdvanceMinutes(4);
        var reused = await Fetch(wrapper);
        _clock.AdvanceMinutes(1);
        await Fetch(wrapper);

        Assert.Same(first, reused);
        Assert.Equal(2, _inner.Calls);
    }

    [Fact]
    public async Task Zero_minimum_interval_asks_on_every_poll_but_still_honours_a_429()
    {
        var wrapper = Wrapper(TimeSpan.Zero);
        _inner.Response = _inner.Ok();
        await Fetch(wrapper);
        await Fetch(wrapper);
        Assert.Equal(2, _inner.Calls);

        _inner.Response = _inner.Limited(TimeSpan.FromSeconds(30));
        await Fetch(wrapper);
        _clock.AdvanceMinutes(4);
        await Fetch(wrapper);

        Assert.Equal(3, _inner.Calls);
    }

    [Fact]
    public async Task Expired_local_token_is_rechecked_on_the_next_poll()
    {
        var wrapper = Wrapper();
        _inner.Response = ProviderSnapshot.Expired(_inner.Id, _inner.DisplayName, "expired");
        await Fetch(wrapper);

        _inner.Response = _inner.Ok();
        var next = await Fetch(wrapper);

        Assert.Equal(ProviderStatus.Ok, next.Status);
        Assert.Equal(2, _inner.Calls);
    }

    [Fact]
    public async Task Error_is_retried_on_the_next_poll_instead_of_after_the_full_interval()
    {
        var wrapper = Wrapper();
        _inner.Response = ProviderSnapshot.Failed(_inner.Id, _inner.DisplayName, "Network error");
        await Fetch(wrapper);

        _clock.Advance(TimeSpan.FromSeconds(10));
        await Fetch(wrapper);
        Assert.Equal(1, _inner.Calls);

        _clock.Advance(TimeSpan.FromSeconds(50));
        _inner.Response = _inner.Ok();
        var recovered = await Fetch(wrapper);

        Assert.Equal(ProviderStatus.Ok, recovered.Status);
        Assert.Equal(2, _inner.Calls);
    }

    [Fact]
    public async Task Transient_error_does_not_erase_the_backoff_history()
    {
        var wrapper = Wrapper();
        _inner.Response = _inner.Limited(TimeSpan.Zero);
        await Fetch(wrapper);
        _clock.AdvanceMinutes(5);
        _inner.Response = ProviderSnapshot.Failed(_inner.Id, _inner.DisplayName, "Network error");
        await Fetch(wrapper);
        _clock.AdvanceMinutes(1);

        _inner.Response = _inner.Limited(TimeSpan.Zero);
        var snapshot = await Fetch(wrapper);

        Assert.Equal(_clock.Now.AddMinutes(10), snapshot.NextAttemptAt);
    }

    [Theory]
    [InlineData("{invalid")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"RetryAt\":\"9999-12-31T23:59:59+00:00\",\"Failures\":99}")]
    public async Task Corrupt_state_file_is_ignored(string content)
    {
        File.WriteAllText(_path, content);
        _inner.Response = _inner.Ok();

        var snapshot = await Fetch(Wrapper());

        Assert.Equal(ProviderStatus.Ok, snapshot.Status);
    }

    [Fact]
    public async Task Far_future_deadline_in_the_state_file_is_capped()
    {
        File.WriteAllText(_path, "{\"RetryAt\":\"9999-12-31T23:59:59+00:00\",\"Failures\":2}");
        _inner.Response = _inner.Ok();
        var wrapper = Wrapper();

        var waiting = await Fetch(wrapper);
        _clock.Advance(UsageBackoffProvider.MaxDelay);
        var after = await Fetch(wrapper);

        Assert.Equal(ProviderStatus.RateLimited, waiting.Status);
        Assert.Equal(ProviderStatus.Ok, after.Status);
    }

    [Fact]
    public async Task State_file_holds_only_a_deadline_and_a_counter()
    {
        _inner.Response = _inner.Limited(TimeSpan.Zero);
        await Fetch(Wrapper());

        using var state = System.Text.Json.JsonDocument.Parse(File.ReadAllText(_path));

        Assert.Equal(new[] { "Failures", "RetryAt" },
            state.RootElement.EnumerateObject().Select(p => p.Name).Order());
        Assert.Single(Directory.GetFiles(_state.Path));
    }

    [Fact]
    public async Task Concurrent_refreshes_make_a_single_request()
    {
        var wrapper = Wrapper();
        _inner.Response = _inner.Ok();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Fetch(wrapper)));

        Assert.Equal(1, _inner.Calls);
    }

    [Fact]
    public async Task Cancellation_is_observed()
    {
        var wrapper = Wrapper();
        _inner.Response = _inner.Ok();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wrapper.FetchSnapshotAsync(cts.Token));
    }

    [Fact]
    public async Task Works_without_a_state_file()
    {
        var wrapper = new UsageBackoffProvider(_inner, FiveMinutes, statePath: null, _clock);
        _inner.Response = _inner.Limited(TimeSpan.Zero);

        var snapshot = await Fetch(wrapper);

        Assert.Equal(ProviderStatus.RateLimited, snapshot.Status);
        Assert.Empty(Directory.GetFiles(_state.Path));
    }
}
