using UsageAI.Providers;

namespace UsageAI.Tests;

public sealed class AntigravityLabelTests
{
    [Theory]
    [InlineData("gemini-5h", "Gemini Models", "Gemini Models · 5h limit")]
    [InlineData("gemini-weekly", "Gemini Models", "Gemini Models · weekly limit")]
    [InlineData("unknown", "Other", "Other")]
    [InlineData(null, null, "Usage")]
    public void Bucket_labels_name_the_period_only_when_it_is_known(string? id, string? displayName, string expected) =>
        Assert.Equal(expected, AntigravityBridge.LabelForBucket(id, displayName));

    [Fact]
    public void Short_window_comes_before_the_weekly_one_within_each_model_group()
    {
        var ordered = AntigravityBridge.OrderWindows(new[]
        {
            new LimitWindow("gemini-weekly", "Gemini weekly", 0, null),
            new LimitWindow("gemini-5h", "Gemini 5h", 0, null),
            new LimitWindow("3p-weekly", "3p weekly", 0, null),
            new LimitWindow("3p-5h", "3p 5h", 0, null),
        });

        Assert.Equal(new[] { "gemini-5h", "gemini-weekly", "3p-5h", "3p-weekly" }, ordered.Select(w => w.Id));
    }
}
