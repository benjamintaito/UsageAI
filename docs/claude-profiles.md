# Claude Code profiles on Windows

UsageAI queries the main Claude Code profile at `%USERPROFILE%\.claude` and discovers any
additional signed-in profile whose folder is named `%USERPROFILE%\.claude-<name>`. Each profile is
a separate Claude account with its own limits.

## Creating a second profile

Open a new PowerShell window and run:

```powershell
$env:CLAUDE_CONFIG_DIR = "$env:USERPROFILE\.claude-personal"
claude
```

If Claude Code doesn't ask you to sign in, type `/login`. Complete the sign-in in the browser with
the other account. Claude Code stores that session inside `.claude-personal`, separate from the
main account.

You don't need to set the variable permanently. Because it is scoped to that window, a normal
terminal keeps using `%USERPROFILE%\.claude`, while the configured terminal uses the second
profile. To reopen the second profile later, repeat the two lines above.

## How it shows up in UsageAI

Once `%USERPROFILE%\.claude-personal\.credentials.json` exists, UsageAI adds **Claude Code
(personal)** on its next poll, at most 60 seconds later. **Refresh now** in the tray menu does the
same immediately. There is no need to restart UsageAI.

| Folder | Shown as |
| --- | --- |
| `%USERPROFILE%\.claude` | Claude Code (organization) |
| `%USERPROFILE%\.claude-personal` | Claude Code (personal) |
| `%USERPROFILE%\.claude-side-project` | Claude Code (side project) |
| The folder `CLAUDE_CONFIG_DIR` pointed to when UsageAI started | Claude Code (*folder name*) |

A `.claude-*` folder without a `.credentials.json` file is ignored, so a profile you never signed
in to does not appear.

Each profile is queried independently, at most every 5 minutes, and keeps its own backoff when
the API answers HTTP 429. Percentages belong to the account signed in to each folder; if two
folders are signed in to the same account, both show the same numbers.

## Removing a profile

Run `/logout` in the terminal configured for that profile, or delete its folder. UsageAI keeps
listing the profile, asking for a sign-in, until it is restarted.

Anthropic documents where credentials are stored and how `CLAUDE_CONFIG_DIR` works in
[Claude Code authentication](https://code.claude.com/docs/en/authentication).
