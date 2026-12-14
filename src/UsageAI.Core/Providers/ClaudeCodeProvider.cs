using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsageAI.Providers;

/// <summary>
/// Reads the OAuth token Claude Code keeps for itself and asks the same
/// <c>/api/oauth/usage</c> endpoint Claude Code's own <c>/usage</c> command uses.
///
/// On Windows and Linux, Claude Code stores that token in a plain file:
/// <c>%USERPROFILE%\.claude\.credentials.json</c> (or wherever
/// <c>CLAUDE_CONFIG_DIR</c> points). This provider only ever reads that file.
/// It never refreshes or rewrites the token; that stays Claude Code's job.
/// The endpoint is not a documented public API, so every unexpected answer
/// becomes a visible status instead of a guess.
/// </summary>
public sealed class ClaudeCodeProvider : IUsageProvider
{
    public string Id { get; }
    public string DisplayName { get; }
    public string ConfigDirectory { get; }

    private static readonly Uri Endpoint = new("https://api.anthropic.com/api/oauth/usage");

    private readonly HttpClient _http;
    private readonly TimeProvider _clock;
    private readonly string _credentialsPath;

    public ClaudeCodeProvider(HttpClient http, string configDirectory, string id, string displayName,
        TimeProvider? clock = null)
    {
        _http = http;
        _clock = clock ?? TimeProvider.System;
        ConfigDirectory = Path.GetFullPath(configDirectory);
        Id = id;
        DisplayName = displayName;
        _credentialsPath = Path.Combine(ConfigDirectory, ".credentials.json");
    }

    public static IReadOnlyList<ClaudeCodeProvider> Discover(HttpClient http) => Discover(http,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"));

    public static IReadOnlyList<ClaudeCodeProvider> Discover(HttpClient http, string userProfile, string? explicitConfigDirectory)
    {
        var root = Path.GetFullPath(userProfile);
        var defaultDirectory = Path.Combine(root, ".claude");
        var candidates = new List<string> { defaultDirectory };
        try
        {
            candidates.AddRange(Directory.EnumerateDirectories(root, ".claude-*", SearchOption.TopDirectoryOnly)
                .Where(path => File.Exists(Path.Combine(path, ".credentials.json")))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (!string.IsNullOrWhiteSpace(explicitConfigDirectory)) candidates.Add(explicitConfigDirectory);

        var result = new List<ClaudeCodeProvider>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            string path;
            try { path = Path.GetFullPath(candidate); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (!seen.Add(path)) continue;
            if (string.Equals(path, defaultDirectory, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(new ClaudeCodeProvider(http, path, "claude", "Claude Code (organization)"));
                continue;
            }
            var directoryName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var slug = directoryName.StartsWith(".claude-", StringComparison.OrdinalIgnoreCase)
                ? directoryName[8..] : directoryName;
            if (string.IsNullOrWhiteSpace(slug)) slug = "profile";
            slug = slug.Replace('-', ' ').Replace('_', ' ');
            result.Add(new ClaudeCodeProvider(http, path, ProfileId(path), $"Claude Code ({slug})"));
        }
        return result;
    }

    private static string ProfileId(string path)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()));
        return "claude-" + Convert.ToHexString(hash.AsSpan(0, 6)).ToLowerInvariant();
    }

    public async Task<ProviderSnapshot> FetchSnapshotAsync(CancellationToken cancellationToken)
    {
        Credentials? credentials;
        try
        {
            credentials = ParseCredentials(ProviderHttp.ReadSmallTextFile(_credentialsPath));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ProviderSnapshot.NeedsAuth(Id, DisplayName,
                "No Claude Code session found. Run `claude` to sign in.");
        }
        catch (JsonException)
        {
            // Claude Code may be rewriting the file right now; the next poll reads it again.
            return ProviderSnapshot.Failed(Id, DisplayName, ".credentials.json is not valid JSON right now.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ProviderSnapshot.Failed(Id, DisplayName, $"Could not read .credentials.json: {ex.Message}");
        }

        if (credentials is not { } session)
        {
            return ProviderSnapshot.NeedsAuth(Id, DisplayName,
                "No Claude subscription sign-in in .credentials.json. Run `claude` and use /login.");
        }

        var now = _clock.GetUtcNow();
        if (session.IsExpiredAt(now))
        {
            // Not signed out: Claude Code rotates this token whenever it
            // runs. Say "old reading" instead of demanding a sign-in that
            // may not be needed.
            return ProviderSnapshot.Expired(Id, DisplayName,
                "The token expired; it will refresh only the next time you use Claude Code.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Headers.Add("anthropic-beta", "oauth-2025-04-20");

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
                    "Claude Code rejected the token. Sign in again with `claude`.");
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
                windows = ParseUsage(body);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                return ProviderSnapshot.Failed(Id, DisplayName, "Unexpected response from the usage endpoint.");
            }

            if (windows.Count == 0)
            {
                return new ProviderSnapshot(Id, DisplayName, ProviderStatus.NothingMetered, windows,
                    Message: "No usage windows reported");
            }

            return new ProviderSnapshot(Id, DisplayName, ProviderStatus.Ok, windows, HeadlineId: "session");
        }
    }

    /// <summary>
    /// The session stored in a <c>.credentials.json</c> payload, or <c>null</c>
    /// when the file holds no subscription sign-in (for example an API-key
    /// setup). Throws <see cref="JsonException"/> for malformed JSON.
    /// </summary>
    internal static Credentials? ParseCredentials(string json)
    {
        var oauth = JsonSerializer.Deserialize<CredentialsFile>(json, JsonOptions)?.ClaudeAiOauth;
        if (string.IsNullOrWhiteSpace(oauth?.AccessToken)) return null;

        // Without a usable expiry the token is simply tried; the server has the last word.
        var expiresAt = oauth.ExpiresAt is { } milliseconds
            ? ProviderHttp.FromUnixMilliseconds(milliseconds)
            : null;
        return new Credentials(oauth.AccessToken, expiresAt);
    }

    /// <summary>
    /// The windows in a usage response body. Throws <see cref="JsonException"/>
    /// for malformed JSON and <see cref="InvalidDataException"/> for a body
    /// that is not a JSON object.
    /// </summary>
    internal static IReadOnlyList<LimitWindow> ParseUsage(string json)
    {
        var payload = JsonSerializer.Deserialize<UsageResponse>(json, JsonOptions)
                      ?? throw new InvalidDataException("Empty response");
        return BuildWindows(payload);
    }

    private static List<LimitWindow> BuildWindows(UsageResponse payload)
    {
        var windows = new List<LimitWindow>();

        if (payload.Limits is not null)
        {
            foreach (var limit in payload.Limits)
            {
                if (limit.ResetsAt is null) continue;
                windows.Add(new LimitWindow(
                    limit.Kind ?? "unknown",
                    LabelForKind(limit.Kind),
                    limit.Percent / 100.0,
                    limit.ResetsAt));
            }
        }

        void MergeNamed(UsageResponse.Window? window, string id, string label)
        {
            if (window is null || window.ResetsAt is null) return;
            if (windows.Any(w => w.Id == id)) return;
            windows.Add(new LimitWindow(id, label, window.Utilization / 100.0, window.ResetsAt));
        }

        // The named windows can still carry a reading the array has already
        // dropped, right when it just rolled over.
        MergeNamed(payload.FiveHour, "session", "Current session");
        MergeNamed(payload.SevenDay, "weekly_all", "Weekly limit");
        MergeNamed(payload.SevenDayOpus, "weekly_opus", "Weekly · Opus");
        MergeNamed(payload.SevenDaySonnet, "weekly_sonnet", "Weekly · Sonnet");
        MergeNamed(payload.SevenDayOAuthApps, "weekly_oauth_apps", "Weekly · OAuth apps");

        return windows
            .OrderBy(w => RankForDisplay(w.Id))
            .ThenBy(w => w.Id, StringComparer.Ordinal)
            .ToList();
    }

    private static int RankForDisplay(string id) => id switch
    {
        "session" => 0,
        "weekly_all" => 1,
        _ => 2,
    };

    private static string LabelForKind(string? kind) => kind switch
    {
        "session" => "Current session",
        "weekly_all" => "Weekly limit",
        "weekly_opus" => "Opus",
        "weekly_sonnet" => "Sonnet",
        null => "Usage",
        _ => kind.Replace("weekly_", "").Replace("_", " "),
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new FlexibleDateTimeOffsetConverter() },
    };

    internal readonly record struct Credentials(string AccessToken, DateTimeOffset? ExpiresAt)
    {
        public bool IsExpiredAt(DateTimeOffset now) => ExpiresAt is { } expiry && expiry <= now;

        // Keeps the token out of any log or debugger string made from this value.
        public override string ToString() => $"Credentials {{ ExpiresAt = {ExpiresAt:u} }}";
    }

    private sealed class CredentialsFile
    {
        [JsonPropertyName("claudeAiOauth")]
        public OAuthPayload? ClaudeAiOauth { get; set; }
    }

    private sealed class OAuthPayload
    {
        [JsonPropertyName("accessToken")]
        public string? AccessToken { get; set; }

        [JsonPropertyName("expiresAt")]
        public double? ExpiresAt { get; set; }
    }

    private sealed class UsageResponse
    {
        [JsonPropertyName("limits")]
        public List<Limit>? Limits { get; set; }

        [JsonPropertyName("five_hour")]
        public Window? FiveHour { get; set; }

        [JsonPropertyName("seven_day")]
        public Window? SevenDay { get; set; }

        [JsonPropertyName("seven_day_opus")]
        public Window? SevenDayOpus { get; set; }

        [JsonPropertyName("seven_day_sonnet")]
        public Window? SevenDaySonnet { get; set; }

        [JsonPropertyName("seven_day_oauth_apps")]
        public Window? SevenDayOAuthApps { get; set; }

        public sealed class Limit
        {
            [JsonPropertyName("kind")]
            public string? Kind { get; set; }

            [JsonPropertyName("percent")]
            public double Percent { get; set; }

            [JsonPropertyName("resets_at")]
            public DateTimeOffset? ResetsAt { get; set; }
        }

        public sealed class Window
        {
            [JsonPropertyName("utilization")]
            public double Utilization { get; set; }

            [JsonPropertyName("resets_at")]
            public DateTimeOffset? ResetsAt { get; set; }
        }
    }
}

/// <summary>
/// Reads a reset time leniently: ISO-8601 with or without fractional seconds,
/// or a Unix timestamp in seconds. Anything else becomes <c>null</c> rather
/// than failing the whole response, because the payload shape is not
/// documented and has varied.
/// </summary>
internal sealed class FlexibleDateTimeOffsetConverter : JsonConverter<DateTimeOffset?>
{
    public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return DateTimeOffset.TryParse(reader.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var value)
                    ? value
                    : null;
            case JsonTokenType.Number:
                return reader.TryGetDouble(out var seconds) ? ProviderHttp.FromUnixSeconds(seconds) : null;
            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue();
        else writer.WriteStringValue(value.Value);
    }
}
