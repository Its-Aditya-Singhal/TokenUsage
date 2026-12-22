# How Token Usage works

Token Usage reads the log files your coding agents already write, adds up the tokens per model, and prices them at API list rates. It never makes a network request and never writes to those logs.

## Where the numbers come from

| Tool | Files read | Override |
| --- | --- | --- |
| Claude Code | `~/.claude/projects/**/*.jsonl` and `~/.config/claude/projects/**/*.jsonl` | `CLAUDE_CONFIG_DIR` (comma-separated list; `projects/` under each is read too) |
| OpenAI Codex | `~/.codex/sessions/**/*.jsonl` and `~/.codex/archived_sessions/**/*.jsonl` | `CODEX_HOME` |

Only files changed in the last 31 days are opened. The app keeps a small in-memory index per file (path, size, inode, how far it has read), so a refresh rereads only what was appended since last time. On macOS the newest logs are read first when the app starts, so the numbers appear while older logs are still loading. The system tells the app when a log changes (FSEvents on macOS, `FileSystemWatcher` on Windows), so there is no polling: new tokens show up within seconds, at most one refresh every 5 seconds while an agent is busy.

### Claude Code

Each assistant line carries a `message.usage` block. Token Usage reads:

| Log field | Counted as |
| --- | --- |
| `input_tokens` | Input |
| `cache_creation.ephemeral_5m_input_tokens` | Cache write (5 minutes) |
| `cache_creation.ephemeral_1h_input_tokens` | Cache write (1 hour) |
| `cache_creation_input_tokens` (older logs) | Cache write (5 minutes) |
| `cache_read_input_tokens` | Cache hit |
| `output_tokens` | Output |

The same response can be logged more than once (for example when a session is resumed), so lines are deduplicated by message id plus request id. Model ids with a date suffix are folded together: `claude-haiku-4-5-20251001` counts as `claude-haiku-4-5`.

### Codex

Codex writes `token_usage_record` lines. The model comes from the line itself or from the most recent `turn_context` / `session_meta` line of the same session. In Codex logs `input_tokens` already includes cached tokens, so:

- Cache hit = `cached_input_tokens`
- Cache write = `cache_write_input_tokens`
- Input = `input_tokens` − cache hit − cache write
- Output = `output_tokens` (reasoning tokens are already inside it)

Lines are deduplicated by `response_id`.

## Pricing

Every model has five rates in US dollars per million tokens: input, 5-minute cache write, 1-hour cache write, cache hit and output.

```
cost = (input × input rate
      + 5m cache writes × 5m write rate
      + 1h cache writes × 1h write rate
      + cache hits × cache hit rate
      + output × output rate) / 1,000,000
```

Some models charge more once a prompt gets long. Where a model has a long-context threshold, any request whose prompt (input plus cache writes plus cache hits) is above it is priced entirely at the long-context rates. The defaults ship with the list prices known at release; you can change any of them under **Token costs → Edit rates and token mix**.

Older Claude models that appear in your logs get their list price automatically. A model the app has never heard of is added with a $0 price, so it shows up but costs nothing until you set its rates.

## Budgets and periods

Each model has a budget per 30 days, $100 by default, editable under **Token costs → Edit rates and token mix**. The period you pick scales it:

| Period | Covers | Budget used |
| --- | --- | --- |
| Today | since local midnight | budget × 1/30 |
| Last 7 days | today and the 6 days before | budget × 7/30 |
| Last 30 days | today and the 29 days before | full budget |

The ring shows spend divided by that scaled budget. It can pass 100%, in which case the label turns red and the card says how much you are over.

The sidebar shows up to six models, highest spend first. If nothing has been used yet in the current period, it shows the models you used in the last 30 days at 0% so the sidebar isn't empty.

## Insights

Click the total at the top of the sidebar to open Insights. Everything there is worked out on your computer from the same logs.

| Figure | How it is worked out |
| --- | --- |
| Total | every visible model, not only the six in the sidebar |
| Change | today: against yesterday up to the same time. 7 days: against the 7 days before. 30 days: not shown, because only 31 days of logs are read |
| Forecast, today | spent so far, plus what you usually spend after this time of day on the active days of the last two weeks |
| Forecast, 7 and 30 days | average per day so far, shown per 30 days or per day |
| Cached | share of prompt tokens served from the cache, and what that saved against sending them uncached |
| Projects | grouped by the working directory named in the log. Git worktrees count toward their project and temporary folders are grouped together. Folder names are read from the log text only; the folders themselves are never opened |

**Copy image** puts a picture of the totals on the clipboard. It leaves out project names.

## Budget alerts

When a model passes 80% and again when it passes 100% of its budget for the period, a small card slides out of the tab for a few seconds. Each level is announced once, and again only after the model has dropped below 70%, for example the next day. Turn it off with **Budget alerts** in settings.

## Currency

Spend is computed in US dollars and converted for display with a fixed rate per currency (defaults: 1 USD = 0.85 EUR, 0.75 GBP, 90 INR). The app does not fetch live exchange rates; edit the rate for the selected currency under **Token costs** if you want it exact. Budgets are set in US dollars and converted the same way.

## Data modes

- **Live feed** reads the logs as described above.
- **Manual** prices token counts you type in per model, useful for estimating a workload or for tools Token Usage can't read.
- **Demo** shows sample models with 10× example rates, so you can see the widget without any logs.

## What is stored

| | macOS | Windows |
| --- | --- | --- |
| Settings and which alerts were shown | user defaults, domain `app.tokenusage.TokenUsage` | `%APPDATA%\TokenUsage` |
| Open at login | Login Items (`SMAppService`) | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` |
| Log index | memory only | memory only |

Nothing else is written to disk.

## Limits

- It is an estimate at API list prices, not your bill. Claude Pro/Max and ChatGPT Plus/Pro subscriptions are billed differently.
- Only Claude Code and Codex logs are read. Usage from the Claude or ChatGPT apps, the web, or other tools does not appear (use Manual mode for those).
- Logs that the tools delete or rotate away are no longer counted.
