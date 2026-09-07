using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsageAI.Providers;

/// <summary>
/// Reads Codex's local session from <c>%USERPROFILE%\.codex\auth.json</c> and
/// asks the same usage endpoint the ChatGPT desktop app / CLI uses.
///
/// Unlike Claude Code, Codex writes this file as plain JSON on every
/// platform — there is no OS keychain involved even on macOS — so this
/// provider is identical in shape to the original Swift one.
/// </summary>
public sealed class CodexProvider : IUsageProvider
{
    public string Id => "codex";
    public string DisplayName => "Codex";

    private static readonly Uri Endpoint = new("https://chatgpt.com/backend-api/wham/usage");

    private readonly HttpClient _http;
    private readonly string _authPath;

    public CodexProvider(HttpClient http)
    {
        _http = http;
        _authPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "auth.json");
    }

    public async Task<ProviderSnapshot> FetchSnapshotAsync(CancellationToken cancellationToken)
    {
        Credential credential;
        try
        {
            credential = ReadCredential();
        }
        catch (FileNotFoundException)
        {
            return ProviderSnapshot.NeedsAuth(Id, DisplayName,
                "No se encontró sesión de Codex. Iniciá sesión en la app o CLI de Codex.");
        }
        catch (Exception ex)
        {
            return ProviderSnapshot.Failed(Id, DisplayName, $"No se pudo leer auth.json: {ex.Message}");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential.AccessToken);
        request.Headers.Add("ChatGPT-Account-Id", credential.AccountId);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };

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
                return ProviderSnapshot.NeedsAuth(Id, DisplayName, "Codex rechazó la sesión. Volvé a iniciar sesión.");
            }
            if ((int)response.StatusCode == 429)
            {
                var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1);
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

            var windows = BuildWindows(payload);
            if (windows.Count == 0)
            {
                return new ProviderSnapshot(Id, DisplayName, ProviderStatus.NothingMetered, windows,
                    Message: "Codex no reportó ventanas de uso");
            }

            return new ProviderSnapshot(Id, DisplayName, ProviderStatus.Ok, windows, HeadlineId: windows[0].Id);
        }
    }

    private Credential ReadCredential()
    {
        if (!File.Exists(_authPath))
        {
            throw new FileNotFoundException(_authPath);
        }

        var json = File.ReadAllText(_authPath);
        var auth = JsonSerializer.Deserialize<AuthFile>(json, JsonOptions)
                   ?? throw new InvalidDataException("JSON vacío");
        var tokens = auth.Tokens ?? throw new InvalidDataException("Falta tokens");

        if (string.IsNullOrWhiteSpace(tokens.AccessToken) || string.IsNullOrWhiteSpace(tokens.AccountId))
        {
            throw new InvalidDataException("access_token o account_id vacíos");
        }

        return new Credential(tokens.AccessToken, tokens.AccountId);
    }

    private static List<LimitWindow> BuildWindows(UsageResponse? payload)
    {
        var windows = new List<LimitWindow>();
        if (payload?.RateLimit is null) return windows;

        void Add(string id, UsageResponse.Window? window)
        {
            if (window?.UsedPercent is null) return;
            var resetsAt = window.ResetAt.HasValue
                ? DateTimeOffset.FromUnixTimeSeconds((long)window.ResetAt.Value)
                : window.ResetAfterSeconds.HasValue
                    ? DateTimeOffset.Now.AddSeconds(window.ResetAfterSeconds.Value)
                    : (DateTimeOffset?)null;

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

    private static string LabelFor(double windowSeconds, string fallback)
    {
        if (windowSeconds <= 0) return fallback == "primary" ? "Sesión actual" : "Ventana larga";
        var minutes = windowSeconds / 60.0;
        if (minutes < 60) return $"Límite de {(int)minutes}m";
        if (minutes < 60 * 24) return $"Límite de {(int)(minutes / 60)}h";
        var days = (int)Math.Round(minutes / (60 * 24));
        return days switch
        {
            7 => "Límite semanal",
            30 => "Límite mensual",
            _ => $"Límite de {days}d",
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly record struct Credential(string AccessToken, string AccountId);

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
