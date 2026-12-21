# Token Usage

A small edge-of-screen widget that shows what your AI coding tools are costing you, for **macOS** and **Windows**.

A thin black tab sits on the right edge of your main screen. Hover it and a sidebar of rings slides out, one per model, each showing how much of that model's budget you have used. Hover a ring for spend and what's left; click it to keep it open. The gear opens settings.

It reads the local logs of **Claude Code** and **OpenAI Codex**, prices every request at API list rates, and never sends anything anywhere.

## Install

### macOS (14 Sonoma or newer, Apple silicon or Intel)

Open Terminal and run:

```bash
curl -fsSL https://raw.githubusercontent.com/Its-Aditya-Singhal/TokenUsage/main/install.sh | bash
```

This puts `TokenUsage.app` in `/Applications` (or `~/Applications` if that isn't writable) and starts it.

### Windows (10 or 11, x64 or ARM64)

Open PowerShell (no admin needed) and run:

```powershell
irm https://raw.githubusercontent.com/Its-Aditya-Singhal/TokenUsage/main/install.ps1 | iex
```

This installs to `%LOCALAPPDATA%\Programs\TokenUsage`, adds a Start menu entry and starts it. The app also has a tray icon with Settings and Quit.

### Manual download

Grab the zip for your system from the [latest release](https://github.com/Its-Aditya-Singhal/TokenUsage/releases/latest):

| File | For |
| --- | --- |
| `TokenUsage-macos.zip` | macOS, universal (Apple silicon and Intel) |
| `TokenUsage-windows-x64.zip` | Windows on Intel or AMD |
| `TokenUsage-windows-arm64.zip` | Windows on ARM (Snapdragon) |

The builds are not signed with a paid certificate:

- **macOS:** after unzipping, move the app to Applications and run `xattr -dr com.apple.quarantine /Applications/TokenUsage.app` once (or right-click → Open).
- **Windows:** if SmartScreen warns you, choose *More info → Run anyway*.

### Ask your AI agent to install it

Paste this into Claude Code, Codex, Cursor or any agent that can run commands:

> Install Token Usage from https://github.com/Its-Aditya-Singhal/TokenUsage on this computer. Follow AGENTS.md in that repo.

[AGENTS.md](AGENTS.md) has the exact steps for each OS, including how to check it worked.

## Using it

- **Open:** move the pointer to the right edge of your main screen, a little above the middle.
- **Details:** hover a ring to see what you've spent and what's left of its budget.
- **Pin:** click a ring (or the pin on its card) to keep the sidebar open.
- **Settings:** click the gear under the rings.
  - **Sidebar:** what the rings show (percent, money and percent, or tokens), data source, period and currency. Also *Open at login* and *Quit*.
  - **Token costs:** a per-model table, token counts and unit prices, and editable rates and budgets.

### Data sources

| Mode | What it shows |
| --- | --- |
| Live feed (default) | Reads Claude Code logs (`~/.claude/projects`, plus `CLAUDE_CONFIG_DIR` if set) and Codex logs (`~/.codex/sessions` and `archived_sessions`, or `CODEX_HOME`). Rescans every 60 seconds and only rereads files that changed. |
| Manual | Token counts you type in per model. |
| Demo | Sample data with 10× example rates. |

Spend is an estimate at API list prices. Subscription plans (Claude Pro/Max, ChatGPT Plus/Pro) are billed differently, so treat it as "what this would cost on the API". Budgets are per 30 days ($100 per model by default) and scale with the period you pick. Unknown models are added automatically; set their price under *Token costs → Edit rates and token mix*.

## Uninstall

macOS:

```bash
curl -fsSL https://raw.githubusercontent.com/Its-Aditya-Singhal/TokenUsage/main/install.sh | bash -s -- --uninstall
```

Windows (PowerShell):

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/Its-Aditya-Singhal/TokenUsage/main/install.ps1))) -Uninstall
```

## Build from source

**macOS** needs the Xcode command line tools (Swift 5.10+):

```bash
./macos/build.sh             # builds macos/build/TokenUsage.app
./macos/build.sh --install   # also copies it to /Applications and starts it
```

**Windows** needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0):

```powershell
dotnet run --project windows/TokenUsage
dotnet publish windows/TokenUsage -c Release -r win-x64 -o out   # one self-contained TokenUsage.exe
```

| Folder | What's inside |
| --- | --- |
| `macos/` | Swift / SwiftUI app (AppKit panel, no dependencies) |
| `windows/` | C# / WPF app on .NET 8 (no dependencies) |
| `install.sh`, `install.ps1` | One-line installers |
| `.github/workflows/` | Builds both apps and publishes releases on `v*` tags |

## Privacy

Everything stays on your computer. The app only reads log files and makes no network requests. Settings are stored in macOS user defaults (`app.tokenusage.TokenUsage`) or in `%APPDATA%\TokenUsage\settings.json` on Windows.

## Credits

Design inspired by a concept by [b.zehrfeldt](https://www.instagram.com/b.zehrfeldt/) on Instagram.

## License

[MIT](LICENSE)
