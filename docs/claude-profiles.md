# Claude Code profiles on Windows

UsageAI queries the main Claude Code profile at `%USERPROFILE%\.claude` and auto-discovers any
additional authenticated profiles whose folder is named `.claude-*`.

## Creating a personal profile

Open a new PowerShell window and run:

```powershell
$env:CLAUDE_CONFIG_DIR = "$env:USERPROFILE\.claude-personal"
claude
```

If Claude Code doesn't ask you to sign in, type `/login`. Complete the sign-in in the browser with
your personal account. Claude Code will store that session inside `.claude-personal`, separate
from the main account.

You don't need to set the variable permanently. By scoping it to that window, a normal terminal
keeps using `%USERPROFILE%\.claude`, while the configured terminal uses the personal profile. To
reopen the personal profile later, repeat the two lines above.

## Showing up in UsageAI

Once `%USERPROFILE%\.claude-personal\.credentials.json` exists, UsageAI adds **Claude Code
(personal)** on its next refresh, which happens at most 60 seconds later. You can also use
**Refresh now** from the tray menu. No need to restart UsageAI.

Each profile keeps its own query state and its own backoff when the API responds with HTTP 429.
Percentages correspond to the account authenticated in each folder. If two profiles are
accidentally authenticated with the same account, both will show the same quota.

Credential location and the use of `CLAUDE_CONFIG_DIR` are documented by Anthropic in
[Claude Code authentication](https://code.claude.com/docs/en/team).
