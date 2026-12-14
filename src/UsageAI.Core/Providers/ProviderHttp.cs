using System.Text;

namespace UsageAI.Providers;

/// <summary>
/// The HTTP and file-reading rules every provider shares, kept in one place
/// so a credential is handled the same way no matter which tool it belongs to.
/// </summary>
internal static class ProviderHttp
{
    /// <summary>Longest a single request to a vendor endpoint may take.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private const int MaxFileBytes = 1024 * 1024;
    private const int MaxResponseBytes = 1024 * 1024;

    /// <summary>
    /// The client used for vendor endpoints. Redirects are not followed: each
    /// request carries a bearer token, and it must only ever reach the host
    /// the provider named.
    /// </summary>
    public static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(15),
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = MaxResponseBytes,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("UsageAI/1.0");
        return client;
    }

    /// <summary>
    /// The wait a 429 asked for, from either form of <c>Retry-After</c>, or
    /// <c>null</c> when the header is missing.
    /// </summary>
    public static TimeSpan? RetryAfter(HttpResponseMessage response, DateTimeOffset now)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta) return delta;
        if (header?.Date is { } date) return date - now;
        return null;
    }

    /// <summary>
    /// Reads a small credentials file that its owning tool may be rewriting
    /// at this very moment: the file is opened without locking the writer
    /// out, and anything implausibly large is refused instead of loaded.
    /// </summary>
    public static string ReadSmallTextFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > MaxFileBytes)
        {
            throw new InvalidDataException("The file is larger than any credentials file should be.");
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>A Unix timestamp in seconds, or <c>null</c> when it is not a usable date.</summary>
    public static DateTimeOffset? FromUnixSeconds(double seconds) => FromUnixMilliseconds(seconds * 1000.0);

    /// <summary>A Unix timestamp in milliseconds, or <c>null</c> when it is not a usable date.</summary>
    public static DateTimeOffset? FromUnixMilliseconds(double milliseconds)
    {
        if (!double.IsFinite(milliseconds)) return null;
        if (milliseconds < MinUnixMilliseconds || milliseconds > MaxUnixMilliseconds) return null;
        return DateTimeOffset.FromUnixTimeMilliseconds((long)milliseconds);
    }

    private static readonly double MinUnixMilliseconds = DateTimeOffset.MinValue.ToUnixTimeMilliseconds();
    private static readonly double MaxUnixMilliseconds = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();
}
