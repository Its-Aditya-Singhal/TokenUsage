# Installing Token Usage (instructions for AI agents)

Token Usage is a small desktop widget for macOS and Windows that shows AI token spend from local Claude Code and Codex logs. If a user asks you to install it from this repository, follow the steps for their operating system. Every step runs without admin rights.

## 1. Detect the OS

- macOS: `uname -s` prints `Darwin`. Requires macOS 14 or newer (`sw_vers -productVersion`).
- Windows: `$env:OS` is `Windows_NT` in PowerShell. Requires Windows 10 or 11, x64 or ARM64.
- Linux is not supported. Tell the user.

## 2a. macOS

Run:

```bash
curl -fsSL https://raw.githubusercontent.com/Its-Aditya-Singhal/TokenUsage/main/install.sh | bash
```

What it does: downloads `TokenUsage-macos.zip` from the latest GitHub release, installs `TokenUsage.app` into `/Applications` (or `~/Applications`), clears the quarantine flag and opens the app. If no release can be downloaded it clones the repo and builds with `macos/build.sh`, which needs the Xcode command line tools (`xcode-select --install`).

Check it worked:

```bash
pgrep -x TokenUsage && ls -d /Applications/TokenUsage.app ~/Applications/TokenUsage.app 2>/dev/null
```

## 2b. Windows

Run in PowerShell (Windows PowerShell 5.1 or PowerShell 7):

```powershell
irm https://raw.githubusercontent.com/Its-Aditya-Singhal/TokenUsage/main/install.ps1 | iex
```

If your shell is not PowerShell (for example Git Bash or cmd), run:

```
powershell -NoProfile -ExecutionPolicy Bypass -Command "irm https://raw.githubusercontent.com/Its-Aditya-Singhal/TokenUsage/main/install.ps1 | iex"
```

What it does: picks `TokenUsage-windows-x64.zip` or `TokenUsage-windows-arm64.zip` from the latest release, extracts a self-contained `TokenUsage.exe` (no .NET install needed) into `%LOCALAPPDATA%\Programs\TokenUsage`, unblocks it, adds a Start menu shortcut and starts it.

Check it worked:

```powershell
Get-Process TokenUsage; Test-Path "$env:LOCALAPPDATA\Programs\TokenUsage\TokenUsage.exe"
```

## 3. Tell the user how to use it

- Move the pointer to the right edge of the main screen, a little above the middle. A sidebar of rings opens, one per model. The shortcut Control-Option-Command-T (macOS) or Ctrl+Alt+Shift+T (Windows) opens it too.
- Hover a ring for spend and budget; click it to pin. Click the total at the top for Insights: a chart, a forecast, and spend by model and project.
- The gear under the rings opens settings (data source, period, currency, screen, rates, budgets, budget alerts, shortcut, open at login, quit).
- On Windows there is also a tray icon (possibly under the `^` arrow) with Insights, Settings, Refresh and Quit.
- Spend is an estimate at API list prices. It is not the bill for a Claude or ChatGPT subscription.

## Update

Run the same install command again. It replaces the app and keeps settings.

## Uninstall

macOS:

```bash
curl -fsSL https://raw.githubusercontent.com/Its-Aditya-Singhal/TokenUsage/main/install.sh | bash -s -- --uninstall
```

Windows:

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/Its-Aditya-Singhal/TokenUsage/main/install.ps1))) -Uninstall
```

## Notes for agents

- Do not use `sudo` or run as administrator; nothing needs it.
- The app makes no network requests. It only reads `~/.claude/projects` (and `CLAUDE_CONFIG_DIR`) and `~/.codex` (or `CODEX_HOME`).
- If the widget shows "No usage", the user has no Claude Code or Codex logs for the chosen period yet. Demo mode in settings shows sample data.
