using UsageAI.Providers;

internal static class ClaudeProfileChecks
{
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "UsageAIProfileChecks-" + Guid.NewGuid().ToString("N"));
        var personal = Path.Combine(root, ".claude-personal");
        var empty = Path.Combine(root, ".claude-empty");
        var custom = Path.Combine(root, "custom-profile");
        Directory.CreateDirectory(personal);
        Directory.CreateDirectory(empty);
        Directory.CreateDirectory(custom);
        File.WriteAllText(Path.Combine(personal, ".credentials.json"), "{}");
        try
        {
            using var http = new HttpClient();
            var profiles = ClaudeCodeProvider.Discover(http, root, custom);
            void Require(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
            Require(profiles.Count == 3, "Default, authenticated discovered, and explicit profiles must be included");
            Require(profiles[0].Id == "claude" && profiles[0].DisplayName == "Claude Code (organization)",
                "Default profile identity must stay compatible");
            Require(profiles.Any(p => p.ConfigDirectory == Path.GetFullPath(personal) &&
                                      p.DisplayName == "Claude Code (personal)"),
                "Authenticated .claude-personal must be discovered and named from its slug");
            Require(profiles.All(p => p.ConfigDirectory != Path.GetFullPath(empty)),
                "Unauthenticated discovered directories must stay hidden");
            var ids = profiles.Select(p => p.Id).ToArray();
            Require(ids.Distinct(StringComparer.Ordinal).Count() == ids.Length,
                "Profiles need stable independent snapshot and cooldown ids");
            var duplicate = ClaudeCodeProvider.Discover(http, root, personal.ToUpperInvariant());
            Require(duplicate.Count == 2, "Windows path casing must not duplicate a profile");
            Console.WriteLine("PASS: default, personal and explicit Claude Code profile discovery and stable identities.");
        }
        finally
        {
            File.Delete(Path.Combine(personal, ".credentials.json"));
            Directory.Delete(personal);
            Directory.Delete(empty);
            Directory.Delete(custom);
            Directory.Delete(root);
        }
    }
}
