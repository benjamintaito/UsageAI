using UsageAI.Providers;

namespace UsageAI.Tests;

internal static class Samples
{
    public static ProviderSnapshot Reading(string name, double value) => new(name, name, ProviderStatus.Ok,
        new[]
        {
            new LimitWindow("session", "Current session", value, DateTimeOffset.Now.AddMinutes(42)),
            new LimitWindow("weekly", "Weekly limit", Math.Min(1, value + .13), DateTimeOffset.Now.AddDays(4)),
        });

    public static ProviderSnapshot[] All() =>
    [
        Reading("Test 0%", 0), Reading("Test 12%", .12), Reading("Test 75%", .75),
        Reading("Test 95%", .95), Reading("Test 100%", 1),
        ProviderSnapshot.Expired("expired", "Long message test",
            "The token expired; it will refresh only the next time you use Claude Code. " +
            "This message must render in full without overlapping the next row."),
    ];
}
