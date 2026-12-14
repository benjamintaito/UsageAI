using UsageAI.Providers;

namespace UsageAI;

/// <summary>
/// Polls every configured provider on a timer and holds the latest snapshot
/// from each. A failed provider does not affect the readings from the others.
/// </summary>
public sealed class UsageStore : IDisposable
{
    public event EventHandler? SnapshotsUpdated;

    private readonly List<IUsageProvider> _providers;
    private readonly Dictionary<string, ProviderSnapshot> _latest = new();
    private readonly Timer _timer;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    public TimeSpan PollInterval { get; }

    /// <param name="pollInterval">Time between polls once <see cref="Start"/> is called.</param>
    /// <param name="additionalProviders">
    /// Extra providers to poll, built with the store's own HTTP client.
    /// </param>
    public UsageStore(TimeSpan pollInterval,
        Func<HttpClient, IEnumerable<IUsageProvider>>? additionalProviders = null)
    {
        PollInterval = pollInterval;

        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("UsageAI/1.0");

        _providers = new List<IUsageProvider>
        {
            new CodexProvider(_http),
        };
        if (additionalProviders is not null)
        {
            _providers.AddRange(additionalProviders(_http));
        }
        AddClaudeProfiles();

        _timer = new Timer(_ => _ = RefreshAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public IReadOnlyList<ProviderSnapshot> Latest
    {
        get { lock (_latest) return _latest.Values.ToList(); }
    }

    public void Start()
    {
        _timer.Change(TimeSpan.Zero, PollInterval);
    }

    public async Task RefreshAsync()
    {
        if (!await _refreshGate.WaitAsync(0).ConfigureAwait(false))
        {
            // A refresh is already running (manual "refresh now" while
            // the timer also fired) — skip rather than pile up requests.
            return;
        }

        try
        {
            // A profile created while UsageAI is running appears on the next
            // refresh, as soon as Claude Code writes its credentials file.
            AddClaudeProfiles();
            var results = await Task.WhenAll(_providers.Select(FetchOneAsync)).ConfigureAwait(false);
            lock (_latest)
            {
                foreach (var snapshot in results)
                {
                    _latest[snapshot.Id] = snapshot;
                }
            }
            SnapshotsUpdated?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private void AddClaudeProfiles()
    {
        var known = _providers.Select(provider => provider.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var profile in ClaudeCodeProvider.Discover(_http))
        {
            if (!known.Add(profile.Id)) continue;
            var fileName = profile.Id == "claude"
                ? "claude-usage-cooldown.json"
                : $"{profile.Id}-usage-cooldown.json";
            _providers.Add(new UsageBackoffProvider(profile, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UsageAI", fileName)));
        }
    }

    private async Task<ProviderSnapshot> FetchOneAsync(IUsageProvider provider)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            return await provider.FetchSnapshotAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return ProviderSnapshot.Failed(provider.Id, provider.DisplayName, ex.Message);
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        _http.Dispose();
        foreach (var provider in _providers.OfType<IDisposable>())
        {
            provider.Dispose();
        }
        _refreshGate.Dispose();
    }
}
