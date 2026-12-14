using System.Net;
using UsageAI.Providers;

namespace UsageAI.Tests;

/// <summary>A clock that only moves when a test says so.</summary>
internal sealed class FakeClock : TimeProvider
{
    public DateTimeOffset Now { get; private set; } = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;

    public void AdvanceMinutes(double minutes) => Advance(TimeSpan.FromMinutes(minutes));
}

/// <summary>A provider that returns whatever the test last put in <see cref="Response"/>.</summary>
internal sealed class FakeProvider(string id = "test-claude", string displayName = "Claude Code (organization)")
    : IUsageProvider
{
    private int _calls;

    public string Id => id;
    public string DisplayName => displayName;
    public int Calls => _calls;
    public ProviderSnapshot? Response { get; set; }
    public Exception? Failure { get; set; }

    public async Task<ProviderSnapshot> FetchSnapshotAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        if (Failure is not null) throw Failure;
        return Response ?? throw new InvalidOperationException("The test did not set a response.");
    }

    public ProviderSnapshot Ok(double fraction = 0.12) => new(Id, DisplayName, ProviderStatus.Ok,
        new[] { new LimitWindow("session", "Session", fraction, null) });

    public ProviderSnapshot Limited(TimeSpan retryAfter) => ProviderSnapshot.Limited(Id, DisplayName, retryAfter);
}

/// <summary>Answers every HTTP request from a delegate and remembers what was asked.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    public static StubHandler Returning(HttpStatusCode status, string body = "", Action<HttpResponseMessage>? configure = null) =>
        new(_ =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
            configure?.Invoke(response);
            return response;
        });

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(respond(request));
    }
}

/// <summary>A scratch directory that is removed when the test ends.</summary>
internal sealed class TempDirectory : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "UsageAITests-" + Guid.NewGuid().ToString("N"));

    public TempDirectory() => Directory.CreateDirectory(Path);

    public string File(string name, string content)
    {
        var path = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { }
    }
}
