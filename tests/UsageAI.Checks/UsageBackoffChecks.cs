using UsageAI.Providers;

internal static class UsageBackoffChecks
{
    public static void Run()
    {
        var path = Path.Combine(Path.GetTempPath(), "UsageAICooldownChecks-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var clock = new Clock();
            var inner = new FakeProvider();
            var wrapper = new UsageBackoffProvider(inner, path, clock);
            ProviderSnapshot Fetch(UsageBackoffProvider? provider = null) =>
                (provider ?? wrapper).FetchSnapshotAsync(default).GetAwaiter().GetResult();
            void Require(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }

            inner.Response = ProviderSnapshot.Limited(inner.Id, inner.DisplayName, TimeSpan.Zero);
            var first = Fetch();
            Require(first.NextAttemptAt == clock.Now.AddMinutes(5), "Retry-After zero must still wait 5 minutes");
            Require(inner.Calls == 1, "First fetch must call provider once");
            for (var i = 0; i < 10; i++) Fetch();
            Require(inner.Calls == 1, "Manual refresh cannot bypass cooldown");
            clock.Advance(1);
            Require(Fetch().RetryAfter == TimeSpan.FromMinutes(4), "Remaining wait must decrease without HTTP calls");

            wrapper = new UsageBackoffProvider(inner, path, clock);
            Fetch();
            Require(inner.Calls == 1, "Restart must preserve cooldown");
            clock.Advance(4);
            Require(Fetch().NextAttemptAt == clock.Now.AddMinutes(10), "Second 429 must wait 10 minutes");
            clock.Advance(10);
            Require(Fetch().NextAttemptAt == clock.Now.AddMinutes(20), "Third 429 must wait 20 minutes");
            clock.Advance(20);
            Require(Fetch().NextAttemptAt == clock.Now.AddMinutes(30), "Fourth 429 must wait 30 minutes");
            clock.Advance(30);
            inner.Response = inner.Response with { RetryAfter = TimeSpan.FromHours(2) };
            Require(Fetch().NextAttemptAt == clock.Now.AddHours(2), "Server's longer Retry-After must not be capped");
            clock.Advance(120);
            inner.Response = new ProviderSnapshot(inner.Id, inner.DisplayName, ProviderStatus.Ok,
                new[] { new LimitWindow("session", "Session", .12, clock.Now.AddHours(4)) });
            var ok = Fetch();
            Require(ok.Status == ProviderStatus.Ok && ok.NextAttemptAt is null, "Success must restore usage");
            var calls = inner.Calls;
            clock.Advance(4);
            Require(ReferenceEquals(ok, Fetch()) && calls == inner.Calls, "Normal polling must reuse the reading for 5 minutes");
            clock.Advance(1);
            inner.Response = ProviderSnapshot.Limited(inner.Id, inner.DisplayName, TimeSpan.FromSeconds(-10));
            Require(Fetch().NextAttemptAt == clock.Now.AddMinutes(5), "Success resets fallback; past date must not cause rapid retry");

            File.WriteAllText(path, "{invalid");
            wrapper = new UsageBackoffProvider(inner, path, clock);
            Require(Fetch().Status == ProviderStatus.RateLimited, "Corrupt cooldown file must not crash startup");
            clock.Advance(5);
            calls = inner.Calls;
            Task.WhenAll(Enumerable.Range(0, 8).Select(_ => wrapper.FetchSnapshotAsync(default))).GetAwaiter().GetResult();
            Require(inner.Calls == calls + 1, "Concurrent refreshes must make only one request");
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            try { wrapper.FetchSnapshotAsync(cts.Token).GetAwaiter().GetResult(); throw new InvalidOperationException("Cancellation ignored"); }
            catch (OperationCanceledException) { }
            Console.WriteLine("PASS: usage-query cooldown, manual/concurrent refresh, restart persistence, longer server delays and recovery.");
        }
        finally { File.Delete(path); }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
        public void Advance(int minutes) => Now = Now.AddMinutes(minutes);
    }

    private sealed class FakeProvider : IUsageProvider
    {
        public string Id => "test-claude";
        public string DisplayName => "Claude Code (organization)";
        public int Calls { get; private set; }
        public ProviderSnapshot Response { get; set; } = null!;
        public async Task<ProviderSnapshot> FetchSnapshotAsync(CancellationToken cancellationToken)
        {
            Calls++;
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            return Response;
        }
    }
}
