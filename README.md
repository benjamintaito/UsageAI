# UsageAI

UsageAI is a Windows system tray app that shows, at a glance, how much usage quota you have left
on **Claude Code** and **Codex** — no terminal, no browser tab, no `claude /usage`. It's an
unofficial Windows port of a similar macOS menu bar utility.

A Windows system tray / menu bar utility for developers and AI coding agents: a rate-limit
tracker, quota monitor and usage dashboard for **Claude Code**, **Anthropic Claude**, **Codex**,
and **ChatGPT/OpenAI CLI** tooling — built with **.NET 8** and **WinForms** as a lightweight
`NotifyIcon` background app.

## What it supports

- **Claude Code (organization)** — reads the main profile in `%USERPROFILE%\.claude` and
  auto-discovers additional authenticated profiles in `%USERPROFILE%\.claude-*` (e.g.
  `.claude-personal`). Each profile queries, independently, the same endpoint `claude /usage` uses
  (`GET /api/oauth/usage`). Shows the 5-hour session, the overall weekly limit, and any per-model
  weekly limits the API includes. Polls at most every 5 minutes; on HTTP 429 it respects
  `Retry-After` and applies a progressive backoff (5, 10, 20, then 30 minutes) if the error repeats.
- **Codex** — reads `%USERPROFILE%\.codex\auth.json` and calls
  `chatgpt.com/backend-api/wham/usage`. Shows its primary window (usually 5 hours) and secondary
  window (usually weekly).
- **Antigravity** — the implementation exists in the code but is disabled: it is neither queried
  nor shown in the panel.

Not supported yet: Cursor, GLM, Grok, or OpenCode. They can be added following the same pattern as
the existing providers in [`src/UsageAI/Providers`](src/UsageAI/Providers).

## Installation

### Requirements

- Windows 10/11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### 1. Clone the repository

```bash
git clone https://github.com/benjamintaito/UsageAI.git
cd UsageAI
```

### 2. Build and run directly

To try it out without producing a standalone build:

```bash
dotnet build
dotnet run --project src/UsageAI/UsageAI.csproj
```

The icon appears in the system tray (it may land in the hidden-icons overflow area; drag it to the
visible tray if you want it always in view).

### 3. Publish a standalone `.exe` (recommended for daily use)

To avoid relying on `dotnet run` every time, publish a single-file executable that doesn't need the
.NET runtime installed on the target machine:

```bash
dotnet publish src/UsageAI/UsageAI.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist
```

The result lands in `dist/UsageAI.exe`. Copy it anywhere you like (for example
`%LOCALAPPDATA%\UsageAI\UsageAI.exe`) and run it.

### 4. (Optional) Start with Windows

From the tray icon's menu (right-click), choose **"Start with Windows"** so UsageAI launches
automatically at sign-in.

> If an older instance is already running, exit it first via **Exit** before replacing the `.exe`
> — Windows locks the file while the process is alive.

## Usage

A tray icon draws a ring colored by how much quota is left (green/amber/red) for whichever
provider is closest to its limit.

- **Left click** opens a panel with per-provider detail: each tool shows every window its API
  reports, with a bar and its reset time. If a provider doesn't publish a limit, the raw count is
  shown without inventing a percentage.
- **Right click** gives access to "Refresh now", "Start with Windows", and "Exit".

The panel order is fixed: **Codex**, `Claude Code (personal)`, then `Claude Code (organization)`.
Additional profiles use their folder name. Bars show **percentage used** (empty track at 0%, green
below 70%, amber from 70%, red from 90%). The panel closes with Escape or a click outside, adapts
to the monitor's DPI, and scrolls when there's a lot of data.

## Using multiple Claude accounts

To add a personal account without signing out of your current session, open a new PowerShell
window and run:

```powershell
$env:CLAUDE_CONFIG_DIR = "$env:USERPROFILE\.claude-personal"
claude
```

If Claude Code doesn't prompt you to sign in automatically, type `/login` and pick the personal
account in the browser. The variable only affects that PowerShell window: running `claude` in
another terminal keeps using the main profile at `%USERPROFILE%\.claude`.

Once Claude Code creates `.claude-personal\.credentials.json`, UsageAI discovers it on the next
refresh (no restart needed) and shows it as **Claude Code (personal)**. You can also force it with
**Refresh now** from the tray menu. Full guide in
[docs/claude-profiles.md](docs/claude-profiles.md).

## Checks (for development)

```powershell
dotnet build tests/UsageAI.Checks -p:Platform=x64
dotnet tests/UsageAI.Checks/bin/x64/Debug/net8.0-windows/UsageAI.Checks.dll --check
```

No extra test packages required. Verifies monitor and edge geometry, height changes, spacing
between text and bars, room for the scrollbar, percentage rendering, and the absence of the panel
handle at construction time. It also exercises Claude Code profile discovery and stable identity,
retry backoff, the wait after a restart, and concurrent queries.

Without `--check`, it opens a review window with buttons for simulated data and live readings.
`--check --render` saves `artifacts/flyout-layout.png` with simulated data; `--check --render-live`
queries the real providers and saves `artifacts/flyout-live.png`. These images are renders of the
panel control itself, not desktop screenshots.

## Architecture (for anyone extending it)

- [`Providers/IUsageProvider.cs`](src/UsageAI/Providers/IUsageProvider.cs) — the interface every
  provider implements.
- `Providers/ClaudeCodeProvider.cs`, `CodexProvider.cs`, `AntigravityProvider.cs` — one file per
  tool; each knows where its credential lives and which endpoint to query. The first discovers one
  instance per authenticated `.claude-*` profile. Antigravity remains implemented but disabled in
  `UsageStore.cs`.
- `Providers/UsageBackoffProvider.cs` — rate-limits Claude Code usage queries; persists the
  post-429 wait in `%LOCALAPPDATA%\UsageAI\claude-usage-cooldown.json` (only a timestamp and a
  counter, never credentials). Both the timer and "Refresh now" respect the backoff.
- `Providers/AntigravityBridge.cs` + `Interop/ProcessCommandLines.cs` + `Interop/TcpTable.cs` —
  find Antigravity's *language server* (which picks a random port on every launch and writes it
  nowhere) by reading its command line via WMI and mapping its PID to the TCP ports it has open.
- `Interop/WindowsCredentialManager.cs` — a `CredEnumerate`/`CredFree` wrapper that only reads
  (never writes) the Windows Credential Manager.
- `UsageStore.cs` — polls every provider every 60 seconds and holds each one's latest reading; a
  failing provider doesn't erase the others' last good reading.
- `UI/TrayIconRenderer.cs` / `UI/FlyoutForm.cs` — draw the icon and the panel.

No provider ever writes or refreshes a credential: if a token expired, it's shown as "pending" and
UsageAI waits for the owning tool (Claude Code or Codex) to renew it the next time it's used.

## Known limitations

- An HTTP 429 while querying Claude Code usage doesn't confirm your conversation quota is
  exhausted: the usage-percentage lookup can be rate-limited while the CLI keeps responding. There
  are [reports of this behavior](https://github.com/anthropics/claude-code/issues/30930). UsageAI
  shows the next retry time; it can't guarantee when Anthropic will serve fresh data again. Other
  providers keep refreshing every 60 seconds regardless.
- No auto-update — you need to rebuild (or download a new release) and replace the `.exe`.

## Contributing

Pull requests are welcome. To add a new provider, look at
[`src/UsageAI/Providers/IUsageProvider.cs`](src/UsageAI/Providers/IUsageProvider.cs) and an
existing provider for reference, and run the checks before opening a PR.

## License

[MIT](LICENSE)

---

**Keywords:** Claude Code usage monitor, Claude Code rate limit tracker, Anthropic Claude quota
dashboard, Codex usage tracker, ChatGPT CLI rate limit, OpenAI Codex quota, Windows system tray app,
WinForms NotifyIcon, .NET 8 devtool, AI coding assistant usage monitor, developer productivity
tooling, menu bar app for Windows, agentic coding tools, LLM usage dashboard.
