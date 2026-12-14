using System.Net;
using System.Text.Json;
using UsageAI.Providers;

namespace UsageAI.Tests;

public sealed class ClaudeCodeProviderTests : IDisposable
{
    private const string Token = "test-access-token-not-a-real-one";

    private const string UsageBody = """
        {
          "five_hour": { "utilization": 12.0, "resets_at": "2026-03-10T15:00:00.123456+00:00" },
          "seven_day": { "utilization": 40, "resets_at": "2026-03-14T00:00:00Z" },
          "seven_day_opus": null,
          "seven_day_sonnet": { "utilization": 3, "resets_at": null },
          "extra_usage": { "is_enabled": false }
        }
        """;

    private readonly TempDirectory _profile = new();
    private readonly FakeClock _clock = new();

    public void Dispose() => _profile.Dispose();

    private void WriteCredentials(DateTimeOffset expiresAt) => _profile.File(".credentials.json",
        JsonSerializer.Serialize(new
        {
            claudeAiOauth = new
            {
                accessToken = Token,
                refreshToken = "r",
                expiresAt = expiresAt.ToUnixTimeMilliseconds(),
                subscriptionType = "max",
            },
        }));

    private ClaudeCodeProvider Provider(StubHandler handler) =>
        new(new HttpClient(handler), _profile.Path, "claude", "Claude Code (organization)", _clock);

    private async Task<ProviderSnapshot> FetchAsync(StubHandler handler)
    {
        var snapshot = await Provider(handler).FetchSnapshotAsync(CancellationToken.None);
        Assert.DoesNotContain(Token, snapshot.Message ?? "");
        return snapshot;
    }

    [Fact]
    public async Task Successful_response_becomes_ordered_windows()
    {
        WriteCredentials(_clock.Now.AddHours(1));
        var handler = StubHandler.Returning(HttpStatusCode.OK, UsageBody);

        var snapshot = await FetchAsync(handler);

        Assert.Equal(ProviderStatus.Ok, snapshot.Status);
        Assert.Equal("session", snapshot.HeadlineId);
        Assert.Equal(new[] { "session", "weekly_all" }, snapshot.Windows.Select(w => w.Id));
        Assert.Equal(0.12, snapshot.Windows[0].UsedFraction!.Value, 6);
        Assert.Equal(0.40, snapshot.Windows[1].UsedFraction!.Value, 6);
        Assert.Equal(new DateTimeOffset(2026, 3, 14, 0, 0, 0, TimeSpan.Zero), snapshot.Windows[1].ResetsAt);
    }

    [Fact]
    public async Task Token_is_sent_only_to_the_anthropic_usage_endpoint()
    {
        WriteCredentials(_clock.Now.AddHours(1));
        var handler = StubHandler.Returning(HttpStatusCode.OK, UsageBody);

        await FetchAsync(handler);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.anthropic.com/api/oauth/usage", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal(Token, request.Headers.Authorization.Parameter);
        Assert.Null(request.Content);
    }

    [Fact]
    public async Task Missing_credentials_file_asks_for_sign_in_without_a_request()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK, UsageBody);

        var snapshot = await FetchAsync(handler);

        Assert.Equal(ProviderStatus.NeedsAuth, snapshot.Status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Missing_profile_directory_asks_for_sign_in()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK, UsageBody);
        var provider = new ClaudeCodeProvider(new HttpClient(handler),
            Path.Combine(_profile.Path, "does-not-exist"), "claude", "Claude Code", _clock);

        var snapshot = await provider.FetchSnapshotAsync(CancellationToken.None);

        Assert.Equal(ProviderStatus.NeedsAuth, snapshot.Status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Expired_token_is_reported_as_pending_without_a_request()
    {
        WriteCredentials(_clock.Now.AddMinutes(-1));
        var handler = StubHandler.Returning(HttpStatusCode.OK, UsageBody);

        var snapshot = await FetchAsync(handler);

        Assert.Equal(ProviderStatus.CredentialExpired, snapshot.Status);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("{\"claudeAiOauth\":{\"accessTo")]
    [InlineData("")]
    public async Task Half_written_credentials_file_is_an_error_not_a_crash(string content)
    {
        _profile.File(".credentials.json", content);
        var handler = StubHandler.Returning(HttpStatusCode.OK, UsageBody);

        var snapshot = await FetchAsync(handler);

        Assert.Equal(ProviderStatus.Error, snapshot.Status);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"claudeAiOauth\":{}}")]
    [InlineData("{\"claudeAiOauth\":{\"accessToken\":\"\"}}")]
    public async Task Credentials_file_without_a_subscription_sign_in_asks_for_sign_in(string content)
    {
        _profile.File(".credentials.json", content);
        var handler = StubHandler.Returning(HttpStatusCode.OK, UsageBody);

        var snapshot = await FetchAsync(handler);

        Assert.Equal(ProviderStatus.NeedsAuth, snapshot.Status);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ProviderStatus.NeedsAuth)]
    [InlineData(HttpStatusCode.Forbidden, ProviderStatus.NeedsAuth)]
    [InlineData(HttpStatusCode.InternalServerError, ProviderStatus.Error)]
    [InlineData(HttpStatusCode.BadGateway, ProviderStatus.Error)]
    [InlineData(HttpStatusCode.Found, ProviderStatus.Error)]
    public async Task Http_failures_become_statuses(HttpStatusCode code, ProviderStatus expected)
    {
        WriteCredentials(_clock.Now.AddHours(1));

        var snapshot = await FetchAsync(StubHandler.Returning(code, "<html>oops</html>"));

        Assert.Equal(expected, snapshot.Status);
        Assert.Empty(snapshot.Windows);
    }

    [Fact]
    public async Task Rate_limit_carries_the_retry_after_seconds()
    {
        WriteCredentials(_clock.Now.AddHours(1));
        var handler = StubHandler.Returning(HttpStatusCode.TooManyRequests, "",
            response => response.Headers.TryAddWithoutValidation("Retry-After", "120"));

        var snapshot = await FetchAsync(handler);

        Assert.Equal(ProviderStatus.RateLimited, snapshot.Status);
        Assert.Equal(TimeSpan.FromSeconds(120), snapshot.RetryAfter);
    }

    [Fact]
    public async Task Rate_limit_understands_a_retry_after_date()
    {
        WriteCredentials(_clock.Now.AddHours(1));
        var handler = StubHandler.Returning(HttpStatusCode.TooManyRequests, "",
            response => response.Headers.RetryAfter =
                new System.Net.Http.Headers.RetryConditionHeaderValue(_clock.Now.AddMinutes(7)));

        var snapshot = await FetchAsync(handler);

        Assert.Equal(TimeSpan.FromMinutes(7), snapshot.RetryAfter);
    }

    [Fact]
    public async Task Rate_limit_without_retry_after_reports_zero()
    {
        WriteCredentials(_clock.Now.AddHours(1));

        var snapshot = await FetchAsync(StubHandler.Returning(HttpStatusCode.TooManyRequests));

        Assert.Equal(ProviderStatus.RateLimited, snapshot.Status);
        Assert.Equal(TimeSpan.Zero, snapshot.RetryAfter);
    }

    [Theory]
    [InlineData("<html>login</html>")]
    [InlineData("[1, 2, 3]")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("{\"five_hour\": \"soon\"}")]
    public async Task Malformed_success_body_is_an_error(string body)
    {
        WriteCredentials(_clock.Now.AddHours(1));

        var snapshot = await FetchAsync(StubHandler.Returning(HttpStatusCode.OK, body));

        Assert.Equal(ProviderStatus.Error, snapshot.Status);
    }

    [Fact]
    public async Task Empty_object_means_nothing_metered()
    {
        WriteCredentials(_clock.Now.AddHours(1));

        var snapshot = await FetchAsync(StubHandler.Returning(HttpStatusCode.OK, "{}"));

        Assert.Equal(ProviderStatus.NothingMetered, snapshot.Status);
    }

    [Fact]
    public async Task Network_failure_and_timeout_are_errors()
    {
        WriteCredentials(_clock.Now.AddHours(1));

        var offline = await FetchAsync(new StubHandler(_ => throw new HttpRequestException("No such host")));
        var timedOut = await FetchAsync(new StubHandler(_ => throw new TaskCanceledException()));

        Assert.Equal(ProviderStatus.Error, offline.Status);
        Assert.Equal(ProviderStatus.Error, timedOut.Status);
        Assert.Contains("timed out", timedOut.Message);
    }

    [Fact]
    public void Limits_array_wins_over_named_windows_and_session_comes_first()
    {
        var windows = ClaudeCodeProvider.ParseUsage("""
            {
              "limits": [
                { "kind": "weekly_opus", "percent": 50, "resets_at": "2026-03-14T00:00:00Z" },
                { "kind": "session", "percent": 10, "resets_at": "2026-03-10T15:00:00Z" },
                { "kind": "weekly_all", "percent": 20, "resets_at": null }
              ],
              "five_hour": { "utilization": 99, "resets_at": "2026-03-10T15:00:00Z" },
              "seven_day": { "utilization": 21, "resets_at": "2026-03-14T00:00:00Z" }
            }
            """);

        Assert.Equal(new[] { "session", "weekly_all", "weekly_opus" }, windows.Select(w => w.Id));
        Assert.Equal(0.10, windows[0].UsedFraction!.Value, 6);
        Assert.Equal(0.21, windows[1].UsedFraction!.Value, 6);
        Assert.Equal("Opus", windows[2].Label);
    }

    [Fact]
    public void Reset_time_may_be_a_unix_timestamp_or_garbage()
    {
        var windows = ClaudeCodeProvider.ParseUsage("""
            {
              "five_hour": { "utilization": 5, "resets_at": 1773150000 },
              "seven_day": { "utilization": 6, "resets_at": { "unexpected": true } },
              "seven_day_opus": { "utilization": 7, "resets_at": "not a date" }
            }
            """);

        var session = Assert.Single(windows);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1773150000), session.ResetsAt);
    }

    [Fact]
    public void Credentials_without_an_expiry_are_tried_rather_than_declared_expired()
    {
        var credentials = ClaudeCodeProvider.ParseCredentials("""{"claudeAiOauth":{"accessToken":"t"}}""");

        Assert.NotNull(credentials);
        Assert.False(credentials.Value.IsExpiredAt(_clock.Now));
        Assert.DoesNotContain("\"t\"", credentials.Value.ToString());
    }

    [Fact]
    public void Credentials_with_an_absurd_expiry_do_not_throw()
    {
        var credentials = ClaudeCodeProvider.ParseCredentials("""{"claudeAiOauth":{"accessToken":"t","expiresAt":1e300}}""");

        Assert.NotNull(credentials);
        Assert.Null(credentials.Value.ExpiresAt);
    }

    [Fact]
    public void Malformed_credentials_throw_a_json_exception() =>
        Assert.ThrowsAny<JsonException>(() => ClaudeCodeProvider.ParseCredentials("{invalid"));
}
