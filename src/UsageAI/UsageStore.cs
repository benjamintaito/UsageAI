using System.Net.Http;
using UsageAI.Providers;

namespace UsageAI;

/// <summary>
/// Polls every configured provider on a timer and holds the latest snapshot
/// from each. A failed provider does not affect the readings from the others.
/// </summary>
public sealed class UsageStore : IDisposable
{
    // El proveedor se conserva implementado para poder reactivarlo más adelante,
    // pero no se registra ni aparece en el panel mientras esta opción sea falsa.
    private static readonly bool EnableAntigravity = false;

    public event EventHandler? SnapshotsUpdated;

    private readonly List<IUsageProvider> _providers;
    private readonly Dictionary<string, ProviderSnapshot> _latest = new();
    private readonly System.Threading.Timer _timer;
    private readonly HttpClient _http;
    private readonly HttpClient _localhostHttp;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    public TimeSpan PollInterval { get; }

    public UsageStore(TimeSpan pollInterval)
    {
        PollInterval = pollInterval;

        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("UsageAI/1.0");

        // Antigravity's local language server serves HTTPS on 127.0.0.1 with a
        // self-signed certificate — trusting it is safe only because the
        // request never leaves the loopback interface.
        var localhostHandler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
        };
        _localhostHttp = new HttpClient(localhostHandler) { Timeout = TimeSpan.FromSeconds(10) };

        _providers = new List<IUsageProvider>
        {
            new CodexProvider(_http),
        };
        if (EnableAntigravity)
        {
            _providers.Add(new AntigravityProvider(_http, _localhostHttp));
        }
        AddClaudeProfiles();

        _timer = new System.Threading.Timer(_ => _ = RefreshAsync(), null, Timeout.Infinite, Timeout.Infinite);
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
            // A refresh is already running (manual "actualizar ahora" while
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
        _localhostHttp.Dispose();
        _refreshGate.Dispose();
    }
}
