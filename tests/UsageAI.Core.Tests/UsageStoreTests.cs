using UsageAI.Providers;

namespace UsageAI.Tests;

public sealed class UsageStoreTests
{
    private static readonly TimeSpan Never = Timeout.InfiniteTimeSpan;

    [Fact]
    public async Task Refresh_stores_one_snapshot_per_provider()
    {
        var codex = new FakeProvider("codex", "Codex");
        var claude = new FakeProvider("claude", "Claude Code");
        codex.Response = codex.Ok(0.3);
        claude.Response = claude.Ok(0.6);
        using var store = new UsageStore(Never, [codex, claude]);

        await store.RefreshAsync();

        Assert.Equal(new[] { "claude", "codex" }, store.Latest.Select(s => s.Id).Order());
    }

    [Fact]
    public async Task A_throwing_provider_becomes_an_error_and_leaves_the_others_alone()
    {
        var good = new FakeProvider("codex", "Codex");
        var bad = new FakeProvider("claude", "Claude Code") { Failure = new InvalidOperationException("boom") };
        good.Response = good.Ok();
        using var store = new UsageStore(Never, [good, bad]);

        await store.RefreshAsync();

        Assert.Equal(ProviderStatus.Ok, store.Latest.Single(s => s.Id == "codex").Status);
        var failed = store.Latest.Single(s => s.Id == "claude");
        Assert.Equal(ProviderStatus.Error, failed.Status);
        Assert.Equal("boom", failed.Message);
    }

    [Fact]
    public async Task Providers_discovered_later_are_added_once()
    {
        var codex = new FakeProvider("codex", "Codex");
        codex.Response = codex.Ok();
        var discovered = new List<IUsageProvider>();
        using var store = new UsageStore(Never, [codex], () => discovered);
        await store.RefreshAsync();
        Assert.Single(store.Latest);

        var profile = new FakeProvider("claude-abc", "Claude Code (personal)");
        profile.Response = profile.Ok();
        discovered.Add(profile);
        // A second instance with the same id stands for the same profile found again.
        discovered.Add(new FakeProvider("claude-abc", "Claude Code (personal)"));
        await store.RefreshAsync();
        await store.RefreshAsync();

        Assert.Equal(2, store.Latest.Count);
        Assert.Equal(2, profile.Calls);
    }

    [Fact]
    public async Task Overlapping_refreshes_do_not_pile_up_requests()
    {
        var release = new TaskCompletionSource();
        var slow = new GatedProvider(release.Task);
        using var store = new UsageStore(Never, [slow]);

        var first = store.RefreshAsync();
        await slow.Started;
        await store.RefreshAsync();
        release.SetResult();
        await first;

        Assert.Equal(1, slow.Calls);
        Assert.Single(store.Latest);
    }

    [Fact]
    public async Task Listeners_are_told_after_each_refresh()
    {
        var codex = new FakeProvider("codex", "Codex");
        codex.Response = codex.Ok();
        using var store = new UsageStore(Never, [codex]);
        var raised = 0;
        store.SnapshotsUpdated += (_, _) => Interlocked.Increment(ref raised);

        await store.RefreshAsync();
        await store.RefreshAsync();

        Assert.Equal(2, raised);
    }

    [Fact]
    public async Task Start_polls_without_being_asked()
    {
        var codex = new FakeProvider("codex", "Codex");
        codex.Response = codex.Ok();
        using var store = new UsageStore(TimeSpan.FromHours(1), [codex]);
        var updated = new TaskCompletionSource();
        store.SnapshotsUpdated += (_, _) => updated.TrySetResult();

        store.Start();
        await updated.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Single(store.Latest);
    }

    [Fact]
    public async Task Refresh_after_dispose_does_nothing()
    {
        var codex = new FakeProvider("codex", "Codex");
        codex.Response = codex.Ok();
        var store = new UsageStore(Never, [codex]);
        store.Dispose();
        store.Dispose();

        await store.RefreshAsync();

        Assert.Equal(0, codex.Calls);
        Assert.Empty(store.Latest);
    }

    private sealed class GatedProvider(Task release) : IUsageProvider
    {
        private readonly TaskCompletionSource _started = new();
        private int _calls;

        public string Id => "slow";
        public string DisplayName => "Slow";
        public int Calls => _calls;
        public Task Started => _started.Task;

        public async Task<ProviderSnapshot> FetchSnapshotAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            _started.TrySetResult();
            await release.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new ProviderSnapshot(Id, DisplayName, ProviderStatus.NothingMetered, Array.Empty<LimitWindow>());
        }
    }
}
