namespace UsageAI.Providers;

/// <summary>
/// A source of usage data for one coding assistant. Every implementation only
/// ever *reads* a credential a tool on this machine already holds — it never
/// signs in on its own and never writes back to the file/credential it reads.
/// </summary>
public interface IUsageProvider
{
    string Id { get; }
    string DisplayName { get; }

    Task<ProviderSnapshot> FetchSnapshotAsync(CancellationToken cancellationToken);
}
