<p align="center">
  <img src="docs/images/hero.png" alt="Token Usage: a sidebar of rings on the right edge of the screen, one per model, with a card showing Claude Opus 5.5 at $71.60 spent and $28.40 left" width="100%">
</p>

<p align="center">
  A small edge-of-screen widget that shows what your AI coding tools are costing you.<br>
  <b>macOS</b> and <b>Windows</b> · reads <b>Claude Code</b> and <b>OpenAI Codex</b> logs · no network, no account
</p>

<p align="center">
  <a href="https://github.com/Its-Aditya-Singhal/TokenUsage/releases/latest"><img src="https://img.shields.io/github/v/release/Its-Aditya-Singhal/TokenUsage?label=release" alt="Latest release"></a>
  <a href="https://github.com/Its-Aditya-Singhal/TokenUsage/actions/workflows/release.yml"><img src="https://github.com/Its-Aditya-Singhal/TokenUsage/actions/workflows/release.yml/badge.svg" alt="Build"></a>
  <img src="https://img.shields.io/badge/macOS-14%2B-black" alt="macOS 14+">
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4" alt="Windows 10 and 11">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT license"></a>
</p>

<p align="center">
  <a href="#install">Install</a> ·
  <a href="#using-it">Using it</a> ·
  <a href="docs/how-it-works.md">How it works</a> ·
  <a href="docs/troubleshooting.md">Troubleshooting</a> ·
  <a href="AGENTS.md">For AI agents</a>
</p>

A thin black tab sits on the right edge of your screen. Hover it and a sidebar of rings slides out, one per model, each showing how much of that model's budget you have used. Click the total for **Insights**: a chart of your spend, a forecast, and which models and projects it went to.

<p align="center">
  <img src="docs/images/demo.webp" alt="The tab opens into a sidebar of rings, a ring shows its card, and the total opens Insights" width="420">
</p>

It reads the local logs of **Claude Code** and **OpenAI Codex**, prices every request at API list rates, and never sends anything anywhere. It updates within seconds of a reply and does nothing while you aren't using it.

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

This installs to `%LOCALAPPDATA%\Programs\TokenUsage`, adds a Start menu entry and starts it. The app also has a tray icon with Insights, Settings, Refresh and Quit.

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

<table>
  <tr>
    <td align="center" width="25%"><img src="docs/images/collapsed.png" alt="Collapsed: a thin black tab on the screen edge"></td>
    <td align="center" width="25%"><img src="docs/images/sidebar.png" alt="Sidebar open with five rings"></td>
    <td align="center" width="25%"><img src="docs/images/hover.png" alt="Hovering a ring shows a card with spent and left"></td>
    <td align="center" width="25%"><img src="docs/images/pinned.png" alt="A pinned card stays open"></td>
  </tr>
  <tr>
    <td align="center"><b>Resting</b><br><sub>a thin tab on the right edge</sub></td>
    <td align="center"><b>Open</b><br><sub>point at the tab</sub></td>
    <td align="center"><b>Hover a ring</b><br><sub>spent and left</sub></td>
    <td align="center"><b>Click to pin</b><br><sub>stays open until you click again</sub></td>
  </tr>
</table>

- **Open:** move the pointer to the right edge of your screen, a little above the middle. Move away and it tucks back in.
- **Shortcut:** press <kbd>⌃</kbd><kbd>⌥</kbd><kbd>⌘</kbd><kbd>T</kbd> on macOS or <kbd>Ctrl</kbd><kbd>Alt</kbd><kbd>Shift</kbd><kbd>T</kbd> on Windows to open the sidebar and hold it open. Press it again, or Esc, to close.
- **Details:** hover a ring to see what you've spent and what's left of its budget. Over budget turns the number red and shows how much over.
- **Pin:** click a ring (or the pin on its card) to keep the sidebar open.
- **Insights:** click the total at the top of the sidebar.
- **Settings:** click the gear under the rings. On Windows the tray icon (possibly under the `^` arrow) also has Insights, Settings, Refresh and Quit.

### Insights

<p align="center"><img src="docs/images/insights.png" alt="Insights: total spend, change, forecast, a daily chart, models and projects" width="475"></p>

- **Total and change** against the period before.
- **Forecast** for the rest of the day, or per 30 days.
- **Chart** by hour or by day. Hover a bar for its models.
- **Cached** shows how much of your prompts came from the cache and what that saved.
- **Models and projects** ranked by spend.
- **Copy image** puts a shareable picture of the totals on the clipboard. It leaves out project names.

### Budget alerts

<p align="center"><img src="docs/images/alert.png" alt="A small card slides out of the tab: Sonnet 5.5 passed 80% of its budget" width="475"></p>

When a model passes 80% and then 100% of its budget, a small card slides out of the tab for a few seconds. Turn it off under *Settings → Budget alerts*.

### What the rings show

<table>
  <tr>
    <td align="center"><img src="docs/images/ring-percent.png" alt="Rings labelled with percent of budget" width="130"></td>
    <td align="center"><img src="docs/images/ring-money.png" alt="Rings labelled with money spent and percent" width="130"></td>
    <td align="center"><img src="docs/images/ring-tokens.png" alt="Rings labelled with token counts" width="130"></td>
  </tr>
  <tr>
    <td align="center"><b>Percent</b><br><sub>share of budget</sub></td>
    <td align="center"><b>$ and %</b><br><sub>spend, then share</sub></td>
    <td align="center"><b>Tokens</b><br><sub>tokens used</sub></td>
  </tr>
</table>

The ring fills with the share of the model's budget used in the chosen period. Each model keeps its own colour; Claude models show an asterisk and OpenAI models a hexagon.

### Settings

<table>
  <tr>
    <td align="center" width="50%"><img src="docs/images/settings-sidebar.png" alt="Sidebar settings: ring labels, data source, period, currency, screen, alerts, shortcut, open at login"></td>
    <td align="center" width="50%"><img src="docs/images/settings-costs.png" alt="Token costs: per-model used, spent and left with a total"></td>
  </tr>
  <tr>
    <td><b>Sidebar</b> · what the rings show, where the numbers come from (Demo, Manual, Live feed), the period (today, last 7 or 30 days), the currency, which screen to use (main, or follow the pointer), budget alerts, the shortcut, <i>Open at login</i> and <i>Quit</i>.</td>
    <td><b>Token costs</b> · every model's share of budget, spend and what's left, with a total.</td>
  </tr>
  <tr>
    <td align="center"><img src="docs/images/costs-details.png" alt="Token usage and unit prices per model"></td>
    <td align="center"><img src="docs/images/costs-edit.png" alt="Editing a model's rates, visibility and budget"></td>
  </tr>
  <tr>
    <td><b>Token usage and unit prices</b> · tokens per kind (input, cache write, cache hit, output) next to the price per million tokens used for each.</td>
    <td><b>Edit rates and token mix</b> · change any model's prices and budget, or hide it from the sidebar. In Manual mode you also type token counts here.</td>
  </tr>
</table>

Changes apply when you press **Save** (or Enter). Esc closes settings without saving.

### Data sources

| Mode | What it shows |
| --- | --- |
| Live feed (default) | Reads Claude Code logs (`~/.claude/projects`, plus `CLAUDE_CONFIG_DIR` if set) and Codex logs (`~/.codex/sessions` and `archived_sessions`, or `CODEX_HOME`). New usage appears within seconds: the app is told when a log changes and reads only what was added. |
| Manual | Token counts you type in per model. |
| Demo | Sample data with 10× example rates. |

Spend is an estimate at API list prices. Subscription plans (Claude Pro/Max, ChatGPT Plus/Pro) are billed differently, so treat it as "what this would cost on the API". Budgets are per 30 days ($100 per model by default) and scale with the period you pick. Unknown models are added automatically at $0; set their price under *Token costs → Edit rates and token mix*.

[How it works](docs/how-it-works.md) explains exactly which log fields are read and how each request is priced. Something off? See [Troubleshooting](docs/troubleshooting.md).

> The screenshots use made-up sample numbers, not anyone's real usage.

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

Tests: `swift test --package-path macos` and `dotnet test windows/TokenUsage.Tests`.

| Folder | What's inside |
| --- | --- |
| `macos/` | Swift / SwiftUI app (AppKit panel, no dependencies) |
| `windows/` | C# / WPF app on .NET 8 (no dependencies) |
| `install.sh`, `install.ps1` | One-line installers |
| `.github/workflows/` | Builds both apps and publishes releases on `v*` tags |
| `docs/` | Guides and the README images |

The README images come from the macOS app itself. `TOKENUSAGE_SNAPSHOT=<folder>` renders each state to a 2× PNG using sample numbers and a throwaway settings store, so it never touches your logs or settings:

```bash
swift build -c release --package-path macos
TOKENUSAGE_SNAPSHOT=/tmp/shots "$(swift build -c release --package-path macos --show-bin-path)/TokenUsage"
```

## Privacy

Everything stays on your computer. The app only reads log files and makes no network requests. Settings are stored in macOS user defaults (`app.tokenusage.TokenUsage`) or in `%APPDATA%\TokenUsage` on Windows (`settings.json`, plus `alerts.json` for the alerts already shown).

## Credits

Design inspired by a concept by [b.zehrfeldt](https://www.instagram.com/b.zehrfeldt/) on Instagram.

## License

[MIT](LICENSE)
