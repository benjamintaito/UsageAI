using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsageAI.Providers;

/// <summary>
/// Reads the OAuth token Claude Code keeps for itself and asks the same
/// `/api/oauth/usage` endpoint Claude Code's own `/usage` command uses.
///
/// On macOS this token lives in the login Keychain. On Windows and Linux,
/// Claude Code has no OS keychain to use, so it writes the same JSON payload
/// to a plain file instead: `%USERPROFILE%\.claude\.credentials.json` (or
/// wherever <c>CLAUDE_CONFIG_DIR</c> points). This provider only ever reads
/// that file — it never refreshes or rewrites the token; that stays Claude
/// Code's job, exactly as in the original macOS app.
/// </summary>
public sealed class ClaudeCodeProvider : IUsageProvider
{
    public string Id { get; }
    public string DisplayName { get; }
    public string ConfigDirectory { get; }

    private static readonly Uri Endpoint = new("https://api.anthropic.com/api/oauth/usage");

    private readonly HttpClient _http;
    private readonly string _credentialsPath;

    public ClaudeCodeProvider(HttpClient http) : this(http,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"),
        "claude", "Claude Code (organización)") { }

    public ClaudeCodeProvider(HttpClient http, string configDirectory, string id, string displayName)
    {
        _http = http;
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
                result.Add(new ClaudeCodeProvider(http, path, "claude", "Claude Code (organización)"));
                continue;
            }
            var directoryName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var slug = directoryName.StartsWith(".claude-", StringComparison.OrdinalIgnoreCase)
                ? directoryName[8..] : directoryName;
            if (string.IsNullOrWhiteSpace(slug)) slug = "perfil";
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
        Credentials credentials;
        try
        {
            credentials = ReadCredentials();
        }
        catch (FileNotFoundException)
        {
            return ProviderSnapshot.NeedsAuth(Id, DisplayName,
                "No se encontró sesión de Claude Code. Ejecutá `claude` para iniciar sesión.");
        }
        catch (Exception ex)
        {
            return ProviderSnapshot.Failed(Id, DisplayName, $"No se pudo leer .credentials.json: {ex.Message}");
        }

        if (credentials.IsExpired)
        {
            // Not signed out — Claude Code rotates this token whenever it
            // runs. The honest thing is to say "old reading", not demand a
            // sign-in that may not be needed.
            return ProviderSnapshot.Expired(Id, DisplayName,
                "El token expiró; se refrescará solo la próxima vez que uses Claude Code.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credentials.AccessToken);
        request.Headers.Add("anthropic-beta", "oauth-2025-04-20");

        HttpResponseMessage response;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return ProviderSnapshot.Failed(Id, DisplayName, $"Error de red: {ex.Message}");
        }

        using (response)
        {
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return ProviderSnapshot.NeedsAuth(Id, DisplayName,
                    "Claude Code rechazó el token. Volvé a iniciar sesión con `claude`.");
            }
            if ((int)response.StatusCode == 429)
            {
                var retryAfter = response.Headers.RetryAfter?.Delta
                    ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow)
                    ?? TimeSpan.Zero;
                return ProviderSnapshot.Limited(Id, DisplayName, retryAfter);
            }
            if (!response.IsSuccessStatusCode)
            {
                return ProviderSnapshot.Failed(Id, DisplayName, $"La API respondió {(int)response.StatusCode}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            UsageResponse? payload;
            try
            {
                payload = await JsonSerializer.DeserializeAsync<UsageResponse>(stream, JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return ProviderSnapshot.Failed(Id, DisplayName, $"Respuesta inesperada: {ex.Message}");
            }

            if (payload is null)
            {
                return ProviderSnapshot.Failed(Id, DisplayName, "Respuesta vacía");
            }

            var windows = BuildWindows(payload);
            if (windows.Count == 0)
            {
                return new ProviderSnapshot(Id, DisplayName, ProviderStatus.NothingMetered, windows,
                    Message: "Sin ventanas de uso reportadas");
            }

            return new ProviderSnapshot(Id, DisplayName, ProviderStatus.Ok, windows, HeadlineId: "session");
        }
    }

    private Credentials ReadCredentials()
    {
        if (!File.Exists(_credentialsPath))
        {
            throw new FileNotFoundException(_credentialsPath);
        }

        var json = File.ReadAllText(_credentialsPath);
        var doc = JsonSerializer.Deserialize<CredentialsFile>(json, JsonOptions)
                  ?? throw new InvalidDataException("JSON vacío");
        var oauth = doc.ClaudeAiOauth ?? throw new InvalidDataException("Falta claudeAiOauth");

        return new Credentials(
            oauth.AccessToken ?? throw new InvalidDataException("Falta accessToken"),
            DateTimeOffset.FromUnixTimeMilliseconds((long)oauth.ExpiresAt),
            oauth.SubscriptionType);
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
        // dropped, right when it just rolled over — see the Swift original.
        MergeNamed(payload.FiveHour, "session", "Sesión actual");
        MergeNamed(payload.SevenDay, "weekly_all", "Límite semanal");
        MergeNamed(payload.SevenDayOpus, "weekly_opus", "Semanal · Opus");
        MergeNamed(payload.SevenDaySonnet, "weekly_sonnet", "Semanal · Sonnet");
        MergeNamed(payload.SevenDayOAuthApps, "weekly_oauth_apps", "Semanal · apps OAuth");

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
        "session" => "Sesión actual",
        "weekly_all" => "Límite semanal",
        "weekly_opus" => "Opus",
        "weekly_sonnet" => "Sonnet",
        null => "Uso",
        _ => kind.Replace("weekly_", "").Replace("_", " "),
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new FlexibleDateTimeOffsetConverter() },
    };

    private readonly record struct Credentials(string AccessToken, DateTimeOffset ExpiresAt, string? SubscriptionType)
    {
        public bool IsExpired => ExpiresAt <= DateTimeOffset.Now;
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
        public double ExpiresAt { get; set; }

        [JsonPropertyName("subscriptionType")]
        public string? SubscriptionType { get; set; }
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
/// Accepts ISO-8601 with or without fractional seconds, which
/// <see cref="DateTimeOffset"/>'s default JSON converter is inconsistent about
/// across payload shapes seen from Anthropic's endpoint.
/// </summary>
internal sealed class FlexibleDateTimeOffsetConverter : JsonConverter<DateTimeOffset?>
{
    public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        var text = reader.GetString();
        if (string.IsNullOrWhiteSpace(text)) return null;
        return DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var value)
            ? value
            : null;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue();
        else writer.WriteStringValue(value.Value);
    }
}
