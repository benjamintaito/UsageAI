using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsageAI.Providers;

/// <summary>
/// A local count of how much Antigravity has actually been used, for when
/// neither the language server bridge nor Google's quota endpoint will say.
/// It is always a plain count, never a percentage — there is no published
/// limit to divide by, and inventing one would put a confident ring on a
/// guess.
/// </summary>
public static class AntigravityActivity
{
    public sealed record Result(int RequestsToday, DateTimeOffset? LastRequest);

    private const string ModelSource = "MODEL";

    public static string TranscriptRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".gemini", "antigravity", "brain");

    public static Result Read(string? root = null, DateTimeOffset? now = null)
    {
        root ??= TranscriptRoot;
        var at = now ?? DateTimeOffset.Now;

        if (!Directory.Exists(root)) return new Result(0, null);

        var today = 0;
        DateTimeOffset? latest = null;

        foreach (var trajectoryDir in Directory.EnumerateDirectories(root))
        {
            var transcriptPath = Path.Combine(trajectoryDir, ".system_generated", "logs", "transcript.jsonl");
            if (!File.Exists(transcriptPath)) continue;

            IEnumerable<string> lines;
            try
            {
                lines = File.ReadLines(transcriptPath);
            }
            catch (IOException)
            {
                continue;
            }

            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                Step? step;
                try
                {
                    step = JsonSerializer.Deserialize<Step>(line, JsonOptions);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (step is null || step.Source != ModelSource) continue;
                if (!DateTimeOffset.TryParse(step.CreatedAt, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out var createdAt))
                {
                    continue;
                }

                if (latest is null || createdAt > latest) latest = createdAt;
                if (createdAt.LocalDateTime.Date == at.LocalDateTime.Date) today++;
            }
        }

        return new Result(today, latest);
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed class Step
    {
        [JsonPropertyName("created_at")]
        public string CreatedAt { get; set; } = "";

        [JsonPropertyName("source")]
        public string? Source { get; set; }
    }
}
