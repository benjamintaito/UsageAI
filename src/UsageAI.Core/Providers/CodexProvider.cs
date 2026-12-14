using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsageAI.Providers;

/// <summary>
/// Reads Codex's local session from <c>%USERPROFILE%\.codex\auth.json</c>
/// (or <c>CODEX_HOME</c>, when set) and asks the usage endpoint the Codex
/// client itself uses. The file is only ever read. The endpoint is not a
/// documented public API, so every unexpected answer becomes a visible
/// status instead of a guess.
/// </summary>
public sealed class CodexProvider : IUsageProvider
{
    public string Id => "codex";
    public string DisplayName => "Codex";

    private static readonly Uri Endpoint = new("https://chatgpt.com/backend-api/wham/usage");

    private readonly HttpClient _http;
    private readonly TimeProvider _clock;
    private readonly string _authPath;

    public CodexProvider(HttpClient http) : this(http, DefaultAuthPath()) { }

    public CodexProvider(HttpClient http, string authPath, TimeProvider? clock = null)
    {
        _http = http;
        _clock = clock ?? TimeProvider.System;
        _authPath = authPath;
    }

    /// <summary>Where Codex keeps <c>auth.json</c>, honouring <c>CODEX_HOME</c> like Codex does.</summary>
    public static string DefaultAuthPath() => AuthPath(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetEnvironmentVariable("CODEX_HOME"));

    internal static string AuthPath(string userProfile, string? codexHome) =>
        Path.Combine(string.IsNullOrWhiteSpace(codexHome) ? Path.Combine(userProfile, ".codex") : codexHome,
            "auth.json");

    public async Task<ProviderSnapshot> FetchSnapshotAsync(CancellationToken cancellationToken)
    {
        Credential? credential;
        try
        {
            credential = ParseCredential(ProviderHttp.ReadSmallTextFile(_authPath));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ProviderSnapshot.NeedsAuth(Id, DisplayName,
                "No Codex session found. Sign in via the Codex app or CLI.");
        }
        catch (JsonException)
        {
            // Codex may be rewriting the file right now; the next poll reads it again.
            return ProviderSnapshot.Failed(Id, DisplayName, "auth.json is not valid JSON right now.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ProviderSnapshot.Failed(Id, DisplayName, $"Could not read auth.json: {ex.Message}");
        }

        if (credential is not { } session)
        {
            return ProviderSnapshot.NeedsAuth(Id, DisplayName,
                "No ChatGPT sign-in in auth.json. Usage limits are not available for API-key logins.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Headers.Add("ChatGPT-Account-Id", session.AccountId);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };

        HttpResponseMessage response;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(ProviderHttp.RequestTimeout);
            response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ProviderSnapshot.Failed(Id, DisplayName, "The usage request timed out.");
        }
        catch (Exception ex)
        {
            return ProviderSnapshot.Failed(Id, DisplayName, $"Network error: {ex.Message}");
        }

        using (response)
        {
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return ProviderSnapshot.NeedsAuth(Id, DisplayName,
                    "Codex rejected the session token. It refreshes the next time you use Codex; sign in again if this persists.");
            }
            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                return ProviderSnapshot.Limited(Id, DisplayName,
                    ProviderHttp.RetryAfter(response, _clock.GetUtcNow()) ?? TimeSpan.Zero);
            }
            if (!response.IsSuccessStatusCode)
            {
                return ProviderSnapshot.Failed(Id, DisplayName, $"The API responded {(int)response.StatusCode}");
            }

            IReadOnlyList<LimitWindow> windows;
            try
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                windows = ParseUsage(body, _clock.GetUtcNow());
            }
            catch (JsonException)
            {
                return ProviderSnapshot.Failed(Id, DisplayName, "Unexpected response from the usage endpoint.");
            }

            if (windows.Count == 0)
            {
                return new ProviderSnapshot(Id, DisplayName, ProviderStatus.NothingMetered, windows,
                    Message: "Codex reported no usage windows");
            }

            return new ProviderSnapshot(Id, DisplayName, ProviderStatus.Ok, windows, HeadlineId: windows[0].Id);
        }
    }

    /// <summary>
    /// The ChatGPT session stored in an <c>auth.json</c> payload, or <c>null</c>
    /// when there is none (for example an API-key login). Throws
    /// <see cref="JsonException"/> for malformed JSON.
    /// </summary>
    internal static Credential? ParseCredential(string json)
    {
        var tokens = JsonSerializer.Deserialize<AuthFile>(json, JsonOptions)?.Tokens;
        if (string.IsNullOrWhiteSpace(tokens?.AccessToken) || string.IsNullOrWhiteSpace(tokens.AccountId))
        {
            return null;
        }

        return new Credential(tokens.AccessToken, tokens.AccountId);
    }

    /// <summary>
    /// The windows in a usage response body. <paramref name="now"/> anchors a
    /// window that only says how many seconds remain until it resets.
    /// Throws <see cref="JsonException"/> for malformed JSON.
    /// </summary>
    internal static IReadOnlyList<LimitWindow> ParseUsage(string json, DateTimeOffset now) =>
        BuildWindows(JsonSerializer.Deserialize<UsageResponse>(json, JsonOptions), now);

    private static List<LimitWindow> BuildWindows(UsageResponse? payload, DateTimeOffset now)
    {
        var windows = new List<LimitWindow>();
        if (payload?.RateLimit is null) return windows;

        void Add(string id, UsageResponse.Window? window)
        {
            if (window?.UsedPercent is null) return;
            DateTimeOffset? resetsAt = null;
            if (window.ResetAt is { } resetAt)
            {
                resetsAt = ProviderHttp.FromUnixSeconds(resetAt);
            }
            else if (window.ResetAfterSeconds is { } seconds && double.IsFinite(seconds) &&
                     Math.Abs(seconds) < MaxResetAfterSeconds)
            {
                resetsAt = now.AddSeconds(seconds);
            }

            windows.Add(new LimitWindow(
                id,
                LabelFor(window.LimitWindowSeconds, id),
                window.UsedPercent.Value / 100.0,
                resetsAt));
        }

        Add("primary", payload.RateLimit.PrimaryWindow);
        Add("secondary", payload.RateLimit.SecondaryWindow);
        return windows;
    }

    // A reset further away than this is not a rate-limit window; ignore it.
    private const double MaxResetAfterSeconds = 366 * 24 * 3600.0;

    internal static string LabelFor(double windowSeconds, string fallback)
    {
        if (windowSeconds <= 0) return fallback == "primary" ? "Current session" : "Long window";
        var minutes = windowSeconds / 60.0;
        if (minutes < 60) return $"{(int)minutes}m limit";
        if (minutes < 60 * 24) return $"{(int)(minutes / 60)}h limit";
        var days = (int)Math.Round(minutes / (60 * 24));
        return days switch
        {
            7 => "Weekly limit",
            30 => "Monthly limit",
            _ => $"{days}d limit",
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    internal readonly record struct Credential(string AccessToken, string AccountId)
    {
        // Keeps the token out of any log or debugger string made from this value.
        public override string ToString() => "Credential { }";
    }

    private sealed class AuthFile
    {
        [JsonPropertyName("tokens")]
        public TokensPayload? Tokens { get; set; }
    }

    private sealed class TokensPayload
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; set; }

        [JsonPropertyName("account_id")]
        public string? AccountId { get; set; }
    }

    private sealed class UsageResponse
    {
        [JsonPropertyName("rate_limit")]
        public RateLimitPayload? RateLimit { get; set; }

        public sealed class RateLimitPayload
        {
            [JsonPropertyName("primary_window")]
            public Window? PrimaryWindow { get; set; }

            [JsonPropertyName("secondary_window")]
            public Window? SecondaryWindow { get; set; }
        }

        public sealed class Window
        {
            [JsonPropertyName("limit_window_seconds")]
            public double LimitWindowSeconds { get; set; }

            [JsonPropertyName("used_percent")]
            public double? UsedPercent { get; set; }

            [JsonPropertyName("reset_at")]
            public double? ResetAt { get; set; }

            [JsonPropertyName("reset_after_seconds")]
            public double? ResetAfterSeconds { get; set; }
        }
    }
}
