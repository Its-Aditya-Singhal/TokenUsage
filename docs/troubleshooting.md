# Troubleshooting

## I can't find the widget

It sits on the **right edge of the main screen**, a little above the middle, as a thin black tab. Move the pointer all the way to that edge. On macOS the main screen is the one with the menu bar; on Windows it is the primary display. If you use several screens, set **Screen** to **Follow pointer** in settings and it moves to whichever screen the pointer is on.

Or press the shortcut: Control-Option-Command-T on macOS, Ctrl+Alt+Shift+T on Windows.

Check it is running:

- macOS: `pgrep -x TokenUsage`
- Windows (PowerShell): `Get-Process TokenUsage`

If it isn't, start it from Applications (macOS) or the Start menu (Windows), or run the install command again.

## The sidebar says "No usage"

Token Usage only sees Claude Code and Codex logs on this computer, for the period you picked.

1. Open settings (gear) and check **Usage data** is **Live feed**.
2. Try **Last 30 days** as the period.
3. Check the logs exist: `ls ~/.claude/projects` and `ls ~/.codex/sessions` (on Windows, `%USERPROFILE%\.claude\projects` and `%USERPROFILE%\.codex\sessions`).
4. If you set `CLAUDE_CONFIG_DIR` or `CODEX_HOME`, the app must see the same variables. On macOS, apps opened from Finder don't inherit your shell's variables; start it from a terminal with `open -a TokenUsage` after exporting them, or move the logs to the default location.

Switch to **Demo** to confirm the widget itself works.

## A model shows $0

It isn't in the built-in price list, so it was added at $0. Set its prices under **Token costs → Edit rates and token mix** and press **Save**.

## The shortcut does nothing

Another app may already use it; settings then says "Shortcut is used by another app". Close that app or change its shortcut, then turn **Shortcut** off and on again. The Token Usage shortcut can't be changed.

## I didn't get a budget alert

Alerts appear only while the sidebar is closed and the data source is **Live feed**. Each level (80% and 100%) is shown once per model until its spend drops below 70% of the budget again.

## The numbers don't match my bill

They aren't meant to. Token Usage prices tokens at API list rates. Subscriptions (Claude Pro/Max, ChatGPT Plus/Pro) charge a flat fee with usage limits, and the API may apply discounts (batch, committed use) that the logs don't show. Read the figure as "what this would have cost on the API".

## macOS: "TokenUsage can't be opened" or "is damaged"

The app is ad-hoc signed, not notarised. The installer clears the quarantine flag for you; if you downloaded the zip by hand, run:

```bash
xattr -dr com.apple.quarantine /Applications/TokenUsage.app
```

or right-click the app and choose **Open** once.

## Windows: SmartScreen warns about the app

The exe is not code-signed. Choose **More info → Run anyway**. The installer also unblocks the file, which usually avoids the prompt.

## Windows: no tray icon

Check the overflow area under the `^` arrow in the taskbar. You can drag the icon onto the taskbar to keep it visible.

## Open at login doesn't stick

- macOS: check **System Settings → General → Login Items** and allow TokenUsage if it's listed as blocked.
- Windows: check **Settings → Apps → Startup** and make sure TokenUsage is on.

## Resetting settings

Quit the app first, then:

- macOS: `defaults delete app.tokenusage.TokenUsage`
- Windows: quit the app, then delete `settings.json` and `alerts.json` in `%APPDATA%\TokenUsage`

## Still stuck?

[Open an issue](https://github.com/Its-Aditya-Singhal/TokenUsage/issues) with your OS version, the app version (from the release you installed) and what you see. Please don't attach your log files; they contain your prompts.
