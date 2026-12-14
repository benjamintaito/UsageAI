using UsageAI.Providers;

namespace UsageAI.Tests;

public sealed class ClaudeProfileDiscoveryTests : IDisposable
{
    private readonly TempDirectory _home = new();
    private readonly HttpClient _http = new();
    private readonly string _personal;
    private readonly string _empty;
    private readonly string _custom;

    public ClaudeProfileDiscoveryTests()
    {
        _personal = Path.Combine(_home.Path, ".claude-personal");
        _empty = Path.Combine(_home.Path, ".claude-empty");
        _custom = Path.Combine(_home.Path, "custom-profile");
        Directory.CreateDirectory(_empty);
        Directory.CreateDirectory(_custom);
        _home.File(Path.Combine(".claude-personal", ".credentials.json"), "{}");
    }

    public void Dispose()
    {
        _http.Dispose();
        _home.Dispose();
    }

    [Fact]
    public void Finds_default_authenticated_and_explicit_profiles()
    {
        var profiles = ClaudeCodeProvider.Discover(_http, _home.Path, _custom);

        Assert.Equal(3, profiles.Count);
        Assert.Equal("claude", profiles[0].Id);
        Assert.Equal("Claude Code (organization)", profiles[0].DisplayName);
        Assert.Contains(profiles, p => p.ConfigDirectory == Path.GetFullPath(_personal) &&
                                       p.DisplayName == "Claude Code (personal)");
        Assert.Contains(profiles, p => p.ConfigDirectory == Path.GetFullPath(_custom) &&
                                       p.DisplayName == "Claude Code (custom profile)");
    }

    [Fact]
    public void Hides_profile_directories_that_were_never_signed_in()
    {
        var profiles = ClaudeCodeProvider.Discover(_http, _home.Path, null);

        Assert.DoesNotContain(profiles, p => p.ConfigDirectory == Path.GetFullPath(_empty));
        Assert.Equal(2, profiles.Count);
    }

    [Fact]
    public void Gives_every_profile_its_own_stable_id()
    {
        var first = ClaudeCodeProvider.Discover(_http, _home.Path, _custom).Select(p => p.Id).ToArray();
        var second = ClaudeCodeProvider.Discover(_http, _home.Path, _custom).Select(p => p.Id).ToArray();

        Assert.Equal(first.Length, first.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(first, second);
    }

    [Fact]
    public void Does_not_duplicate_a_profile_named_with_different_casing()
    {
        var profiles = ClaudeCodeProvider.Discover(_http, _home.Path, _personal.ToUpperInvariant());

        Assert.Equal(2, profiles.Count);
    }

    [Fact]
    public void Survives_a_home_directory_that_does_not_exist()
    {
        var profiles = ClaudeCodeProvider.Discover(_http, Path.Combine(_home.Path, "missing"), null);

        Assert.Single(profiles);
    }
}
