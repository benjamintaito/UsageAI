namespace UsageAI.Providers;

/// <summary>
/// Providers that exist in the code but are not part of the app yet.
/// </summary>
internal static class ExperimentalProviders
{
    // Antigravity support is experimental and switched off: it depends on
    // internal Google endpoints and on the layout of Antigravity's local
    // language server, and has not been verified against current builds.
    // While this is false the provider is never created, so its credential
    // is never read and no request is made on its behalf.
    private static readonly bool EnableAntigravity = false;

    public static IEnumerable<IUsageProvider> Create(HttpClient http) =>
        EnableAntigravity ? [new AntigravityProvider(http)] : [];
}
