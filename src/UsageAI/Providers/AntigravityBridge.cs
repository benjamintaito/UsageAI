using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using UsageAI.Interop;

namespace UsageAI.Providers;

/// <summary>
/// Asks Antigravity's own local language server for the account's quota,
/// instead of asking Google directly. Google's own quota endpoint answers 403
/// "no valid license" for a personal account because it judges *which client*
/// is calling — Antigravity's own window has the same problem and solves it
/// the same way, by asking the language server that already holds both the
/// credential and the client identity Google insists on.
///
/// This only works while Antigravity is running, which is honest: the figure
/// comes from Antigravity, so Antigravity has to be there.
/// </summary>
public static class AntigravityBridge
{
    public sealed record Endpoint(IReadOnlyList<int> Ports, string CsrfToken);

    private const string CsrfHeader = "x-codeium-csrf-token";
    private const string ServicePath = "/exa.language_server_pb.LanguageServerService/RetrieveUserQuotaSummary";

    /// <summary>
    /// The CSRF token is passed to the language server on its command line —
    /// there is no file it is written to, because the server itself picks its
    /// port at runtime (<c>--https_server_port 0</c>) and never records it.
    /// </summary>
    public static Endpoint? Discover()
    {
        var candidate = ProcessCommandLines.All().FirstOrDefault(p =>
            p.CommandLine.Contains("language_server", StringComparison.OrdinalIgnoreCase) &&
            p.CommandLine.Contains("--csrf_token", StringComparison.OrdinalIgnoreCase));

        if (candidate is null) return null;

        var token = ValueOfFlag("--csrf_token", candidate.CommandLine);
        if (token is null) return null;

        var ports = TcpTable.ListeningPortsForProcess(candidate.ProcessId);
        return ports.Count == 0 ? null : new Endpoint(ports, token);
    }

    private static string? ValueOfFlag(string flag, string commandLine)
    {
        var parts = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            // Handles both `--flag value` and `--flag=value`.
            if (parts[i] == flag) return parts[i + 1].Trim('"');
            if (parts[i].StartsWith(flag + "=", StringComparison.Ordinal))
            {
                return parts[i][(flag.Length + 1)..].Trim('"');
            }
        }
        return null;
    }

    public static async Task<IReadOnlyList<LimitWindow>> QuotaAsync(
        Endpoint endpoint, HttpClient localhostClient, CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        foreach (var port in endpoint.Ports)
        {
            try
            {
                var windows = await QuotaOnPortAsync(port, endpoint.CsrfToken, localhostClient, cancellationToken)
                    .ConfigureAwait(false);
                if (windows.Count > 0) return windows;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }
        if (lastError is not null) throw lastError;
        return Array.Empty<LimitWindow>();
    }

    private static async Task<IReadOnlyList<LimitWindow>> QuotaOnPortAsync(
        int port, string token, HttpClient client, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://127.0.0.1:{port}{ServicePath}")
        {
            Content = JsonContent.Create(new { forceRefresh = true }),
        };
        request.Headers.Add(CsrfHeader, token);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await client.SendAsync(request, cts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return Array.Empty<LimitWindow>();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return ParseWindows(await JsonSerializer.DeserializeAsync<QuotaResponse>(
            stream, JsonOptions, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// The server reports what is *left*, not what is spent — inverted here,
    /// once, so every caller sees "used" the same way regardless of provider.
    /// </summary>
    private static IReadOnlyList<LimitWindow> ParseWindows(QuotaResponse? response)
    {
        var groups = response?.Response?.Groups;
        if (groups is null) return Array.Empty<LimitWindow>();

        var windows = new List<LimitWindow>();
        foreach (var group in groups)
        {
            foreach (var bucket in group.Buckets ?? Enumerable.Empty<QuotaResponse.Bucket>())
            {
                if (bucket.RemainingFraction is not (>= 0 and <= 1)) continue;
                windows.Add(new LimitWindow(
                    bucket.BucketId ?? group.DisplayName ?? "quota",
                    LabelForBucket(bucket.BucketId, group.DisplayName ?? bucket.DisplayName),
                    1 - bucket.RemainingFraction.Value,
                    ParseResetTime(bucket.ResetTime)));
            }
        }
        return OrderWindows(windows);
    }

    /// <summary>Keeps model groups together and puts their short window before the weekly one.</summary>
    public static IReadOnlyList<LimitWindow> OrderWindows(IEnumerable<LimitWindow> windows) => windows
        .Select((window, index) => (window, index))
        .GroupBy(item => BucketFamily(item.window.Id), StringComparer.OrdinalIgnoreCase)
        .SelectMany(group => group
            .OrderBy(item => PeriodRank(item.window.Id))
            .ThenBy(item => item.index)
            .Select(item => item.window))
        .ToList();

    private static string BucketFamily(string id)
    {
        foreach (var suffix in new[] { "-5h", "-weekly" })
            if (id.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return id[..^suffix.Length];
        return id;
    }

    private static int PeriodRank(string id)
    {
        if (id.EndsWith("-5h", StringComparison.OrdinalIgnoreCase)) return 0;
        if (id.EndsWith("-weekly", StringComparison.OrdinalIgnoreCase)) return 1;
        return 2;
    }

    public static string LabelForBucket(string? id, string? displayName)
    {
        var label = string.IsNullOrWhiteSpace(displayName) ? "Uso" : displayName;
        if (id?.EndsWith("-5h", StringComparison.OrdinalIgnoreCase) == true)
            return $"{label} · límite de 5h";
        if (id?.EndsWith("-weekly", StringComparison.OrdinalIgnoreCase) == true)
            return $"{label} · límite semanal";
        return label;
    }

    internal static DateTimeOffset? ParseResetTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed class QuotaResponse
    {
        [JsonPropertyName("response")]
        public Body? Response { get; set; }

        public sealed class Body
        {
            [JsonPropertyName("groups")]
            public List<Group>? Groups { get; set; }
        }

        public sealed class Group
        {
            [JsonPropertyName("displayName")]
            public string? DisplayName { get; set; }

            [JsonPropertyName("buckets")]
            public List<Bucket>? Buckets { get; set; }
        }

        public sealed class Bucket
        {
            [JsonPropertyName("bucketId")]
            public string? BucketId { get; set; }

            [JsonPropertyName("displayName")]
            public string? DisplayName { get; set; }

            [JsonPropertyName("remainingFraction")]
            public double? RemainingFraction { get; set; }

            [JsonPropertyName("resetTime")]
            public string? ResetTime { get; set; }
        }
    }
}
