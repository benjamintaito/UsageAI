using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using UsageAI.Interop;

namespace UsageAI.Providers;

/// <summary>
/// Reads Antigravity's Google OAuth token from Windows Credential Manager and
/// reports the account's Gemini quota. Google's own quota endpoint answers
/// 403 for a personal/consumer account ("no valid license of this product"),
/// so the real figure — when it exists at all — comes from asking
/// Antigravity's own language server via <see cref="AntigravityBridge"/>.
///
/// Nothing here is invented: an account Google won't answer for gets a plain
/// request count with no percentage.
///
/// Experimental and not registered by default; see <see cref="ExperimentalProviders"/>.
/// </summary>
public sealed class AntigravityProvider : IUsageProvider, IDisposable
{
    public string Id => "gemini";
    public string DisplayName => "Antigravity";

    private static readonly Uri LoadCodeAssistEndpoint =
        new("https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist");
    private static readonly Uri QuotaEndpoint =
        new("https://cloudcode-pa.googleapis.com/v1internal:retrieveUserQuotaSummary");

    private readonly HttpClient _http;
    private readonly HttpClient _localhostHttp;

    private AntigravityBridge.Endpoint? _cachedBridge;
    private bool _everBridged;

    public AntigravityProvider(HttpClient http)
    {
        _http = http;

        // Antigravity's local language server serves HTTPS on 127.0.0.1 with
        // a self-signed certificate. Accepting it is limited to loopback
        // addresses, where the request never leaves this machine; for any
        // other host the normal certificate checks still apply.
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (request, _, _, errors) =>
                errors == System.Net.Security.SslPolicyErrors.None || request.RequestUri is { IsLoopback: true },
        };
        _localhostHttp = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
    }

    public void Dispose() => _localhostHttp.Dispose();

    public async Task<ProviderSnapshot> FetchSnapshotAsync(CancellationToken cancellationToken)
    {
        Credential credential;
        try
        {
            credential = ReadCredential() ??
                throw new FileNotFoundException("Antigravity credential not found");
        }
        catch (Exception ex)
        {
            return ProviderSnapshot.NeedsAuth(Id, DisplayName,
                $"No Antigravity session found ({ex.Message}). Sign in via the app.");
        }

        if (credential.IsExpired)
        {
            return ProviderSnapshot.Expired(Id, DisplayName,
                "The token expired; Antigravity will refresh it only the next time it's used.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, LoadCodeAssistEndpoint)
        {
            Content = JsonContent.Create(new { metadata = new { pluginType = "GEMINI" } }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential.AccessToken);

        HttpResponseMessage response;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return ProviderSnapshot.Failed(Id, DisplayName, $"Network error: {ex.Message}");
        }

        using (response)
        {
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return ProviderSnapshot.NeedsAuth(Id, DisplayName, "Antigravity rejected the session.");
            }
            if ((int)response.StatusCode == 429)
            {
                var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1);
                return ProviderSnapshot.Limited(Id, DisplayName, retryAfter);
            }
            if (!response.IsSuccessStatusCode)
            {
                return ProviderSnapshot.Failed(Id, DisplayName, $"The API responded {(int)response.StatusCode}");
            }

            // 1) Antigravity's own language server, if it is running.
            var localWindows = await LocalQuotaAsync(cancellationToken).ConfigureAwait(false);
            if (localWindows is { Count: > 0 })
            {
                _everBridged = true;
                return new ProviderSnapshot(Id, DisplayName, ProviderStatus.Ok, localWindows,
                    HeadlineId: "gemini-weekly");
            }

            // 2) It answered before and is not answering now: an old reading,
            // not a sign that the account is broken — Antigravity's port
            // changes on every launch.
            if (_everBridged)
            {
                return ProviderSnapshot.Expired(Id, DisplayName, "Antigravity is not open right now.");
            }

            // 3) Google directly — works only for a licensed (non-personal) account.
            var googleWindows = await TryGoogleQuotaAsync(credential.AccessToken, cancellationToken)
                .ConfigureAwait(false);
            if (googleWindows is { Count: > 0 })
            {
                return new ProviderSnapshot(Id, DisplayName, ProviderStatus.Ok, googleWindows);
            }

            // 4) Not licensed for a real number: report our own count, honestly
            // labelled as a count with no limit, never a fabricated percentage.
            var activity = AntigravityActivity.Read();
            var label = activity.RequestsToday > 0
                ? "Requests today · no published limit"
                : "No requests today";
            return new ProviderSnapshot(Id, DisplayName, ProviderStatus.Ok,
                new[] { new LimitWindow("requests", label, null, null, activity.RequestsToday) });
        }
    }

    private async Task<IReadOnlyList<LimitWindow>?> LocalQuotaAsync(CancellationToken cancellationToken)
    {
        if (_cachedBridge is { } cached)
        {
            try
            {
                var windows = await AntigravityBridge.QuotaAsync(cached, _localhostHttp, cancellationToken)
                    .ConfigureAwait(false);
                if (windows.Count > 0) return windows;
            }
            catch
            {
                // Falls through to rediscovery below.
            }
        }

        var fresh = AntigravityBridge.Discover();
        _cachedBridge = fresh;
        if (fresh is null) return null;

        try
        {
            return await AntigravityBridge.QuotaAsync(fresh, _localhostHttp, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private async Task<IReadOnlyList<LimitWindow>?> TryGoogleQuotaAsync(string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, QuotaEndpoint)
        {
            Content = JsonContent.Create(new { }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var payload = await JsonSerializer.DeserializeAsync<QuotaResponse>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            return ParseGoogleQuota(payload);
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<LimitWindow> ParseGoogleQuota(QuotaResponse? payload)
    {
        var buckets = new List<QuotaResponse.Bucket>();
        if (payload?.QuotaGroups is not null)
        {
            foreach (var group in payload.QuotaGroups)
            {
                buckets.AddRange(group.Buckets ?? Enumerable.Empty<QuotaResponse.Bucket>());
            }
        }
        if (payload?.Buckets is not null) buckets.AddRange(payload.Buckets);

        var windows = new List<LimitWindow>();
        foreach (var bucket in buckets)
        {
            if (bucket.Limit is not > 0) continue;
            if (bucket.Used is not (>= 0)) continue;
            if (bucket.Used > bucket.Limit * 1.5) continue;

            var label = bucket.DisplayName ?? bucket.Name ?? "Usage";
            windows.Add(new LimitWindow(
                bucket.Name ?? label, AntigravityBridge.LabelForBucket(bucket.Name, label),
                bucket.Used.Value / bucket.Limit.Value,
                AntigravityBridge.ParseResetTime(bucket.ResetTime)));
        }
        return AntigravityBridge.OrderWindows(windows);
    }

    private static Credential? ReadCredential()
    {
        var stored = WindowsCredentialManager.FindNewest(target => target.Contains("gemini", StringComparison.OrdinalIgnoreCase))
                     ?? WindowsCredentialManager.FindNewest(target => target.Contains("antigravity", StringComparison.OrdinalIgnoreCase));
        if (stored is null) return null;

        var text = System.Text.Encoding.UTF8.GetString(stored.Blob);
        const string prefix = "go-keyring-base64:";
        if (text.StartsWith(prefix, StringComparison.Ordinal))
        {
            text = text[prefix.Length..];
        }

        byte[] jsonBytes;
        try
        {
            jsonBytes = Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            // Some keyring backends store the JSON payload directly, with no
            // base64 wrapper at all.
            jsonBytes = System.Text.Encoding.UTF8.GetBytes(text);
        }

        var decoded = JsonSerializer.Deserialize<StoredPayload>(jsonBytes, JsonOptions);
        if (decoded?.Token?.AccessToken is null || decoded.Token.Expiry is null) return null;

        if (!DateTimeOffset.TryParse(decoded.Token.Expiry, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var expiry))
        {
            return null;
        }

        return new Credential(decoded.Token.AccessToken, expiry, decoded.AuthMethod ?? "unknown");
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly record struct Credential(string AccessToken, DateTimeOffset ExpiresAt, string AuthMethod)
    {
        public bool IsExpired => ExpiresAt <= DateTimeOffset.Now;
    }

    private sealed class StoredPayload
    {
        [JsonPropertyName("auth_method")]
        public string? AuthMethod { get; set; }

        [JsonPropertyName("token")]
        public TokenPayload? Token { get; set; }

        public sealed class TokenPayload
        {
            [JsonPropertyName("access_token")]
            public string? AccessToken { get; set; }

            [JsonPropertyName("expiry")]
            public string? Expiry { get; set; }
        }
    }

    private sealed class QuotaResponse
    {
        [JsonPropertyName("quotaGroups")]
        public List<Group>? QuotaGroups { get; set; }

        [JsonPropertyName("buckets")]
        public List<Bucket>? Buckets { get; set; }

        public sealed class Group
        {
            [JsonPropertyName("displayName")]
            public string? DisplayName { get; set; }

            [JsonPropertyName("buckets")]
            public List<Bucket>? Buckets { get; set; }
        }

        public sealed class Bucket
        {
            [JsonPropertyName("name")]
            public string? Name { get; set; }

            [JsonPropertyName("displayName")]
            public string? DisplayName { get; set; }

            [JsonPropertyName("used")]
            public double? Used { get; set; }

            [JsonPropertyName("limit")]
            public double? Limit { get; set; }

            [JsonPropertyName("resetTime")]
            public string? ResetTime { get; set; }
        }
    }
}
