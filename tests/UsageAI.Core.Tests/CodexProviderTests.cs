using System.Net;
using System.Text.Json;
using UsageAI.Providers;

namespace UsageAI.Tests;

public sealed class CodexProviderTests : IDisposable
{
    private const string Token = "test-codex-token-not-a-real-one";
    private const string AccountId = "00000000-0000-0000-0000-000000000000";

    private const string UsageBody = """
        {
          "plan_type": "plus",
          "rate_limit": {
            "allowed": true,
            "primary_window": { "used_percent": 31, "limit_window_seconds": 18000, "reset_after_seconds": 600, "reset_at": 1773150000 },
            "secondary_window": { "used_percent": 64.5, "limit_window_seconds": 604800, "reset_after_seconds": 86400 }
          }
        }
        """;

    private readonly TempDirectory _home = new();
    private readonly FakeClock _clock = new();

    public void Dispose() => _home.Dispose();

    private string WriteAuth(string? content = null) => _home.File("auth.json", content ??
        $$"""{"OPENAI_API_KEY":null,"tokens":{"id_token":"i","access_token":"{{Token}}","refresh_token":"r","account_id":"{{AccountId}}"},"last_refresh":"2026-03-10T00:00:00Z"}""");

    private async Task<ProviderSnapshot> FetchAsync(StubHandler handler, string? authPath = null)
    {
        var provider = new CodexProvider(new HttpClient(handler),
            authPath ?? Path.Combine(_home.Path, "auth.json"), _clock);
        var snapshot = await provider.FetchSnapshotAsync(CancellationToken.None);
        Assert.DoesNotContain(Token, snapshot.Message ?? "");
        return snapshot;
    }

    [Fact]
    public async Task Successful_response_becomes_primary_and_secondary_windows()
    {
        WriteAuth();

        var snapshot = await FetchAsync(StubHandler.Returning(HttpStatusCode.OK, UsageBody));

        Assert.Equal(ProviderStatus.Ok, snapshot.Status);
        Assert.Equal("primary", snapshot.HeadlineId);
        Assert.Equal(new[] { "5h limit", "Weekly limit" }, snapshot.Windows.Select(w => w.Label));
        Assert.Equal(0.31, snapshot.Windows[0].UsedFraction!.Value, 6);
        Assert.Equal(0.645, snapshot.Windows[1].UsedFraction!.Value, 6);
        // An absolute reset time wins; a relative one is anchored to "now".
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1773150000), snapshot.Windows[0].ResetsAt);
        Assert.Equal(_clock.Now.AddDays(1), snapshot.Windows[1].ResetsAt);
    }

    [Fact]
    public async Task Token_is_sent_only_to_the_chatgpt_usage_endpoint()
    {
        WriteAuth();
        var handler = StubHandler.Returning(HttpStatusCode.OK, UsageBody);

        await FetchAsync(handler);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://chatgpt.com/backend-api/wham/usage", request.RequestUri!.ToString());
        Assert.Equal(Token, request.Headers.Authorization!.Parameter);
        Assert.Equal(AccountId, Assert.Single(request.Headers.GetValues("ChatGPT-Account-Id")));
        Assert.Null(request.Content);
    }

    [Fact]
    public async Task Missing_auth_file_asks_for_sign_in_without_a_request()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK, UsageBody);

        var snapshot = await FetchAsync(handler, Path.Combine(_home.Path, "nowhere", "auth.json"));

        Assert.Equal(ProviderStatus.NeedsAuth, snapshot.Status);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("{\"OPENAI_API_KEY\":\"placeholder\",\"tokens\":null}")]
    [InlineData("{\"tokens\":{\"access_token\":\"a\"}}")]
    [InlineData("{}")]
    public async Task Auth_file_without_a_chatgpt_session_asks_for_sign_in(string content)
    {
        WriteAuth(content);
        var handler = StubHandler.Returning(HttpStatusCode.OK, UsageBody);

        var snapshot = await FetchAsync(handler);

        Assert.Equal(ProviderStatus.NeedsAuth, snapshot.Status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Half_written_auth_file_is_an_error_not_a_crash()
    {
        WriteAuth("{\"tokens\":{\"access_to");
        var handler = StubHandler.Returning(HttpStatusCode.OK, UsageBody);

        var snapshot = await FetchAsync(handler);

        Assert.Equal(ProviderStatus.Error, snapshot.Status);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ProviderStatus.NeedsAuth)]
    [InlineData(HttpStatusCode.Forbidden, ProviderStatus.NeedsAuth)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ProviderStatus.Error)]
    [InlineData(HttpStatusCode.MovedPermanently, ProviderStatus.Error)]
    public async Task Http_failures_become_statuses(HttpStatusCode code, ProviderStatus expected)
    {
        WriteAuth();

        var snapshot = await FetchAsync(StubHandler.Returning(code, "<html>oops</html>"));

        Assert.Equal(expected, snapshot.Status);
    }

    [Fact]
    public async Task Rate_limit_carries_retry_after()
    {
        WriteAuth();
        var handler = StubHandler.Returning(HttpStatusCode.TooManyRequests, "",
            response => response.Headers.TryAddWithoutValidation("Retry-After", "90"));

        var snapshot = await FetchAsync(handler);

        Assert.Equal(ProviderStatus.RateLimited, snapshot.Status);
        Assert.Equal(TimeSpan.FromSeconds(90), snapshot.RetryAfter);
    }

    [Theory]
    [InlineData("<html>Just a moment...</html>")]
    [InlineData("{\"rate_limit\": 5}")]
    [InlineData("")]
    public async Task Malformed_success_body_is_an_error(string body)
    {
        WriteAuth();

        var snapshot = await FetchAsync(StubHandler.Returning(HttpStatusCode.OK, body));

        Assert.Equal(ProviderStatus.Error, snapshot.Status);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"rate_limit\":{}}")]
    [InlineData("{\"rate_limit\":{\"primary_window\":{\"limit_window_seconds\":18000}}}")]
    public async Task Response_without_windows_means_nothing_metered(string body)
    {
        WriteAuth();

        var snapshot = await FetchAsync(StubHandler.Returning(HttpStatusCode.OK, body));

        Assert.Equal(ProviderStatus.NothingMetered, snapshot.Status);
    }

    [Fact]
    public async Task Network_failure_is_an_error()
    {
        WriteAuth();

        var snapshot = await FetchAsync(new StubHandler(_ => throw new HttpRequestException("No such host")));

        Assert.Equal(ProviderStatus.Error, snapshot.Status);
    }

    [Fact]
    public void Absurd_reset_values_are_dropped_instead_of_throwing()
    {
        var windows = CodexProvider.ParseUsage("""
            {"rate_limit":{
              "primary_window":{"used_percent":1,"reset_at":1e300},
              "secondary_window":{"used_percent":2,"reset_after_seconds":1e300}}}
            """, new FakeClock().Now);

        Assert.Equal(2, windows.Count);
        Assert.All(windows, window => Assert.Null(window.ResetsAt));
    }

    [Theory]
    [InlineData(0, "primary", "Current session")]
    [InlineData(0, "secondary", "Long window")]
    [InlineData(900, "primary", "15m limit")]
    [InlineData(18000, "primary", "5h limit")]
    [InlineData(86400, "secondary", "1d limit")]
    [InlineData(604800, "secondary", "Weekly limit")]
    [InlineData(2592000, "secondary", "Monthly limit")]
    public void Window_length_becomes_a_label(double seconds, string id, string expected) =>
        Assert.Equal(expected, CodexProvider.LabelFor(seconds, id));

    [Fact]
    public void Codex_home_overrides_the_default_location()
    {
        var home = Path.Combine("home", "someone");

        Assert.Equal(Path.Combine(home, ".codex", "auth.json"), CodexProvider.AuthPath(home, null));
        Assert.Equal(Path.Combine(home, ".codex", "auth.json"), CodexProvider.AuthPath(home, "  "));
        Assert.Equal(Path.Combine("elsewhere", "auth.json"), CodexProvider.AuthPath(home, "elsewhere"));
    }

    [Fact]
    public void Malformed_auth_file_throws_a_json_exception() =>
        Assert.ThrowsAny<JsonException>(() => CodexProvider.ParseCredential("{invalid"));
}
