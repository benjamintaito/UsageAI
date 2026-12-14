using UsageAI.Providers;

namespace UsageAI;

/// <summary>
/// Polls every configured provider on a timer and holds the latest snapshot
/// from each. A failed provider does not affect the readings from the others.
/// </summary>
public sealed class UsageStore : IDisposable
{
    /// <summary>How long a Claude Code reading is reused before the endpoint is asked again.</summary>
    public static readonly TimeSpan ClaudeMinimumInterval = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Raised, on a thread-pool thread, after a refresh stored new snapshots.</summary>
    public event EventHandler? SnapshotsUpdated;

    private readonly List<IUsageProvider> _providers;
    private readonly Func<IEnumerable<IUsageProvider>>? _discover;
    private readonly Dictionary<string, ProviderSnapshot> _latest = new(StringComparer.Ordinal);
    private readonly Timer _timer;
    private readonly HttpClient? _http;
    private readonly CancellationTokenSource _shutdown = new();
    private int _refreshing;
    private volatile bool _disposed;

    public TimeSpan PollInterval { get; }

    /// <summary>
    /// A store for Codex and every Claude Code profile found on this machine.
    /// </summary>
    /// <param name="pollInterval">Time between polls once <see cref="Start"/> is called.</param>
    /// <param name="additionalProviders">
    /// Extra providers to poll, built with the store's own HTTP client.
    /// </param>
    public UsageStore(TimeSpan pollInterval,
        Func<HttpClient, IEnumerable<IUsageProvider>>? additionalProviders = null)
        : this(pollInterval, ProviderHttp.CreateClient(), additionalProviders) { }

    private UsageStore(TimeSpan pollInterval, HttpClient http,
        Func<HttpClient, IEnumerable<IUsageProvider>>? additionalProviders)
        : this(pollInterval,
            DefaultProviders(http, additionalProviders),
            () => ClaudeCodeProvider.Discover(http).Select(profile => WithBackoff(profile, ClaudeMinimumInterval)))
    {
        _http = http;
    }

    /// <summary>A store over a fixed set of providers, plus any that <paramref name="discover"/> finds later.</summary>
    internal UsageStore(TimeSpan pollInterval, IEnumerable<IUsageProvider> providers,
        Func<IEnumerable<IUsageProvider>>? discover = null)
    {
        PollInterval = pollInterval;
        _providers = providers.ToList();
        _discover = discover;
        AddDiscoveredProviders();
        _timer = new Timer(_ => _ = RefreshCoreAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public IReadOnlyList<ProviderSnapshot> Latest
    {
        get { lock (_latest) return _latest.Values.ToList(); }
    }

    public void Start() => _timer.Change(TimeSpan.Zero, PollInterval);

    /// <summary>
    /// Asks every provider once. Safe to call from the UI thread: the work,
    /// including the file reads that come before any network request, runs
    /// on the thread pool. If a refresh is already running, this returns
    /// without starting a second one.
    /// </summary>
    public Task RefreshAsync() => Task.Run(RefreshCoreAsync);

    private async Task RefreshCoreAsync()
    {
        if (_disposed) return;
        if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0)
        {
            // A refresh is already running (manual "refresh now" while
            // the timer also fired): skip rather than pile up requests.
            return;
        }

        try
        {
            // A profile created while UsageAI is running appears on the next
            // refresh, as soon as Claude Code writes its credentials file.
            AddDiscoveredProviders();
            IUsageProvider[] providers;
            lock (_providers) providers = _providers.ToArray();
            var results = await Task.WhenAll(providers.Select(FetchOneAsync)).ConfigureAwait(false);
            if (_disposed) return;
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
            Volatile.Write(ref _refreshing, 0);
        }
    }

    private void AddDiscoveredProviders()
    {
        if (_discover is null) return;
        var discovered = _discover().ToList();
        lock (_providers)
        {
            var known = _providers.Select(provider => provider.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var provider in discovered)
            {
                if (known.Add(provider.Id)) _providers.Add(provider);
            }
        }
    }

    private async Task<ProviderSnapshot> FetchOneAsync(IUsageProvider provider)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            cts.CancelAfter(ProviderTimeout);
            return await provider.FetchSnapshotAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return ProviderSnapshot.Failed(provider.Id, provider.DisplayName, "The usage check timed out.");
        }
        catch (Exception ex)
        {
            return ProviderSnapshot.Failed(provider.Id, provider.DisplayName, ex.Message);
        }
    }

    private static List<IUsageProvider> DefaultProviders(HttpClient http,
        Func<HttpClient, IEnumerable<IUsageProvider>>? additionalProviders)
    {
        // Codex is asked on every poll, but a 429 from it is honoured the same way.
        var providers = new List<IUsageProvider> { WithBackoff(new CodexProvider(http), TimeSpan.Zero) };
        if (additionalProviders is not null) providers.AddRange(additionalProviders(http));
        return providers;
    }

    private static UsageBackoffProvider WithBackoff(IUsageProvider provider, TimeSpan minimumInterval) =>
        new(provider, minimumInterval, Path.Combine(StateDirectory, $"{provider.Id}-usage-cooldown.json"));

    /// <summary>Where the post-429 waits are remembered. Nothing else is written to disk.</summary>
    public static string StateDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UsageAI");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Dispose();
        _shutdown.Cancel();
        _http?.Dispose();
        IDisposable[] owned;
        lock (_providers) owned = _providers.OfType<IDisposable>().ToArray();
        foreach (var provider in owned)
        {
            provider.Dispose();
        }
        _shutdown.Dispose();
    }
}
