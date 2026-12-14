# UsageAI

[![CI](https://github.com/benjamintaito/UsageAI/actions/workflows/ci.yml/badge.svg)](https://github.com/benjamintaito/UsageAI/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

UsageAI is a Windows system tray app that shows how much of your **Claude Code** and **Codex**
rate limits you have used, and when each limit resets.

![The UsageAI panel showing Codex and two Claude Code profiles, each with its usage bars and time to reset](docs/images/panel.png)

Both tools tell you this only when you ask: `/usage` in Claude Code, `/status` in Codex. UsageAI
keeps the same numbers one glance away in the tray, for every account you are signed in to, so you
find out you are close to a limit before a long task stops halfway. It began as a Windows port of
a macOS menu bar utility with the same idea.

It is a small WinForms app on .NET 10. It has no settings file, no installer and no account of its
own: it reads the sign-ins Claude Code and Codex already keep on your machine.

## What it shows

**Tray icon.** A ring that fills with the highest usage among your providers: green below 70%,
amber from 70%, red from 90%. It also turns red when a provider needs you to sign in or returned
an error. Hovering shows a one-line summary with a short entry per provider.

![Tray icon at 41%, 78% and 93% usage: a green, an amber and a red ring](docs/images/tray-icons.png)

**Panel.** Left-click the icon. Each provider lists every limit window its API reports, with the
percentage used, a bar, and the time left until it resets.

| Provider | Windows shown |
| --- | --- |
| Claude Code, one entry per profile | Current session (5 hours), weekly limit, and the per-model weekly limits the API includes (Opus, Sonnet, OAuth apps) |
| Codex | Primary window (usually 5 hours) and secondary window (usually weekly), labelled by their real length |

When there is no percentage to show, the panel says why instead of guessing: sign-in needed,
token expired, usage check rate-limited, or the error the endpoint returned.

## How it gets the data

UsageAI only reads. It never writes, refreshes or deletes a credential.

| | Claude Code | Codex |
| --- | --- | --- |
| Local file read | `%USERPROFILE%\.claude\.credentials.json`, the same file in every `%USERPROFILE%\.claude-*` folder, and in `%CLAUDE_CONFIG_DIR%` if set | `%USERPROFILE%\.codex\auth.json`, or `%CODEX_HOME%\auth.json` if set |
| Fields used | `claudeAiOauth.accessToken`, `claudeAiOauth.expiresAt` | `tokens.access_token`, `tokens.account_id` |
| Request | `GET https://api.anthropic.com/api/oauth/usage` | `GET https://chatgpt.com/backend-api/wham/usage` |
| How often | At most every 5 minutes per profile | Every 60 seconds |

These are the endpoints the tools themselves use to show your usage.

### Privacy

- The only network requests are the two above. Each access token is sent to its own vendor over
  HTTPS and nowhere else; redirects are not followed.
- No telemetry, no analytics, no update check, no log files.
- Tokens are read from the files above for each request and held in memory only. They are never
  written to disk, logged or shown in the UI.
- UsageAI writes two things, both optional or tiny:
  - `%LOCALAPPDATA%\UsageAI\<provider>-usage-cooldown.json`, after a provider answers HTTP 429.
    It holds a retry time and a counter so the wait survives a restart.
  - The `UsageAI` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, only while
    **Start with Windows** is ticked.

### When things go wrong

- **Expired token.** UsageAI does not refresh tokens. It shows the provider as pending until you
  next use Claude Code or Codex, which renews the token; the reading returns on the next poll.
- **HTTP 429.** The provider is left alone for as long as `Retry-After` says, and at least 5
  minutes, growing to 10, 20 and 30 minutes if it keeps happening (24 hours at most). **Refresh
  now** does not bypass the wait. A 429 on the usage check does not mean your quota is exhausted;
  see [this report](https://github.com/anthropics/claude-code/issues/30930).
- **Other errors** (no network, HTTP 5xx, a response in an unexpected shape, a credentials file
  caught mid-write) show as an error for that provider and are retried on the next poll. The other
  providers keep their readings.

## Requirements

- Windows 10 or 11, x64 or ARM64.
- Claude Code and/or Codex signed in with a subscription account on the same Windows user.
  API-key logins have no usage windows to show.
- To build from source: the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
  Release builds are self-contained and need no .NET install.

## Install

### Download

Pushing a version tag makes GitHub Actions build a self-contained `UsageAI-<version>-win-x64.exe`
and `UsageAI-<version>-win-arm64.exe` and attach them to the
[Releases](https://github.com/benjamintaito/UsageAI/releases) page with their SHA-256 sums. If a
release is listed there, download the file for your machine, put it anywhere (for example
`%LOCALAPPDATA%\UsageAI\`) and run it. The executable is not code-signed, so Windows SmartScreen
will ask for confirmation the first time.

### Build from source

```powershell
git clone https://github.com/benjamintaito/UsageAI.git
cd UsageAI
dotnet run --project src/UsageAI
```

To produce the same single-file executable the release workflow builds:

```powershell
dotnet publish src/UsageAI -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

The result is `dist\UsageAI.exe`. Use `-r win-arm64` on ARM devices.

## Usage

Run `UsageAI.exe`. There is no window; the icon appears in the system tray. Windows may put it in
the hidden-icons overflow, from where you can drag it next to the clock.

- **Left-click** opens the panel. It closes with Escape or a click anywhere else.
- **Right-click** opens the menu:
  - **Refresh now** asks every provider again, within the limits described above.
  - **Start with Windows** launches UsageAI when you sign in.
  - **Exit** closes it.

Only one copy runs per Windows session; starting it again does nothing. To replace the
executable, choose **Exit** first, because Windows locks the file while it runs.

The panel lists Codex first, then additional Claude Code profiles, then the main Claude Code
profile.

## Multiple Claude accounts

UsageAI shows one entry per Claude Code profile. The main profile, `%USERPROFILE%\.claude`,
appears as **Claude Code (organization)**. Any signed-in folder named `%USERPROFILE%\.claude-<name>`
appears as **Claude Code (\<name\>)**, and so does the folder `CLAUDE_CONFIG_DIR` pointed to when
UsageAI started.

To add a second account without signing out of the first one, start Claude Code once with its own
configuration folder:

```powershell
$env:CLAUDE_CONFIG_DIR = "$env:USERPROFILE\.claude-personal"
claude
```

UsageAI picks the new profile up within a minute, without a restart. The full walkthrough is in
[docs/claude-profiles.md](docs/claude-profiles.md).

## Limitations

- **Unofficial endpoints.** Neither usage endpoint is a documented public API, and the two
  credential files are private formats of their tools. Any of them can change without notice. When
  that happens UsageAI shows an error or "no usage windows reported" for that provider; it does not
  crash and does not invent numbers, but it will need an update to work again.
- **Not affiliated.** This is an independent project. It is not affiliated with, endorsed by or
  supported by Anthropic or OpenAI. Use it under the terms of your own accounts.
- **Claude Code freshness.** Readings can be a few minutes old: that endpoint is asked at most
  every 5 minutes, because polling it more often gets rate-limited.
- **Antigravity is not supported.** The repository contains an experimental provider for Google
  Antigravity. It is switched off in the code, never runs, and has not been verified against
  current Antigravity builds.
- **Fixed profile labels.** The main Claude Code profile is always labelled "organization"; other
  profiles take their folder name.
- **No auto-update.** To update, replace the executable.
- **Windows only.**

## Project layout

```
src/UsageAI.Core/       Platform-neutral logic (net10.0)
  Providers/            Claude Code and Codex providers, request pacing and 429 backoff
  Presentation/         Text shown in the tray and panel, colour bands, panel placement
  UsageStore.cs         Polls the providers and holds the latest reading of each
src/UsageAI/            The tray app (net10.0-windows, WinForms)
  Program.cs            Tray icon, menu and lifetime
  UI/                   Panel, usage bar, tray icon drawing
  StartupManager.cs     "Start with Windows" (per-user Run key)
  Providers/, Interop/  Experimental Antigravity provider and the Win32 calls it needs
tests/UsageAI.Core.Tests/   xUnit tests for the core; run on any OS
tests/UsageAI.Tests/        xUnit tests for the WinForms parts; Windows only
tools/UsageAI.Preview/      Opens the panel with sample or live data
docs/                       Guides
```

A provider implements [`IUsageProvider`](src/UsageAI.Core/Providers/IUsageProvider.cs): given a
cancellation token, return a `ProviderSnapshot` with a status and a list of limit windows.
[`CodexProvider`](src/UsageAI.Core/Providers/CodexProvider.cs) is the shortest complete example.

## Development

```powershell
dotnet build
dotnet test tests/UsageAI.Core.Tests
dotnet test tests/UsageAI.Tests        # Windows only
```

The core tests cover provider response and credential parsing, HTTP status handling (with a stub
handler, never the real endpoints), backoff, profile discovery, the polling store, text
formatting and panel placement. The Windows tests cover panel layout, bar rendering and tray icon
handle cleanup.

The solution also compiles on Linux, which is enough to run the core tests there; the app and
the Windows tests need Windows to run.

To look at the panel without waiting for real data:

```powershell
dotnet run --project tools/UsageAI.Preview                          # window with sample and live buttons
dotnet run --project tools/UsageAI.Preview -- --render panel.png    # save the panel with sample data
```

The screenshots in this README come from the **Render preview** workflow in GitHub Actions. Run it
by hand from the Actions tab; it renders the panel and the tray icon on a Windows runner and
uploads the PNGs as an artifact.

CI builds with warnings as errors and runs the tests on `windows-latest` for every push and pull
request. Formatting follows [.editorconfig](.editorconfig); run `dotnet format` before committing.

Pull requests are welcome.

## License

[MIT](LICENSE)
