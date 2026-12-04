# Codex Live Monitor

Codex Live Monitor is a Windows tray app with a compact widget and a dashboard. It tracks context usage, token history, recent requests, and remaining five-hour and weekly quotas. The dashboard estimates how much a fresh chat might save and shows how much of the recorded spend comes from the most expensive requests.

The screenshots below use sample data.

![Compact widget](compact-demo.png)

The blue and purple outlines show the percentage remaining in the five-hour and weekly quotas. The white triangles track time until reset, moving toward the start of each outline as the reset approaches. Hover over a quota label or outline for the countdown and local reset time.

![Dashboard](details-demo.png)

## Install on Windows

Choose the files for Windows x64 or ARM64 in [GitHub Releases](https://github.com/nikmedoed/token_monitor/releases). Both packages include .NET.

- **Installer** (`*-setup.exe`) installs for the current user, adds a Start menu shortcut, and supports uninstalling from Windows Settings.
- **Portable** (`*-portable.zip`) contains `TokenMonitor.exe`. Extract it and run the executable. Preferences are stored in the current user's Windows profile for both packages.

For a local build and installation from the project directory, use the .NET 10 SDK and run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1
```

The installer publishes a self-contained executable and installs it under `%LOCALAPPDATA%\Programs\Codex Live Monitor`. The installed app runs without a separate .NET installation. The portable build is also available under `bin\publish\<runtime>\TokenMonitor.exe`.

Search for **Codex Live Monitor** in Start. Right-click the result and select **Pin to Start** or **Pin to taskbar**, depending on where you want it. The Start menu shortcut opens the dashboard. Launching the app again while it is running brings the existing dashboard forward.

To start automatically when you sign in, open the dashboard and select **Start at Windows sign-in**. This setting applies to your Windows account. At sign-in, the dashboard opens and adds a tray icon. Clear the checkbox to disable startup.

Release builds check GitHub at startup and offer **Check for updates** in the tray menu. The installed app downloads the matching installer, verifies its SHA-256 against GitHub, and starts a silent per-user update. The installer waits for the monitor to exit, replaces it in the existing installation directory, and launches the updated monitor. The portable app shows an update notification and can open the download page from the tray menu. Checks require a publicly readable GitHub release and send no journal data.

## GitHub Actions builds

**Windows builds** automatically runs when you push a version tag such as `v0.0.2`. Once the builds and x64 installation check pass, GitHub Releases gets the portable ZIP and Setup installer for Windows x64 and ARM64. For a test build, run the workflow manually on a branch and download the `0.0.0` packages from the run's **Summary** under **Artifacts**. Builds are unsigned.

The current desktop app uses Windows-only WPF, WinForms, and Windows APIs. macOS and Linux require porting the desktop shell before adding builds.

## Controls

- Click the widget to open the dashboard, or drag it to move it. Its position is saved between runs. On first launch it sits about 105 logical pixels from the left edge and 6 above the bottom edge of the primary display.
- Closing the dashboard leaves the widget and tray icon running. The tray menu can show or hide the widget, switch data sources, or quit.
- The pushpin toggles whether the dashboard stays above other windows. It is enabled by default.
- **DEMO** appears when sample data is active. Click it to return to session logs.
- Click the journal name in the dashboard header to choose a session or switch back to **Follow the most recent journal**.
- In live mode, select **Statistics across local journals** to open the panel with aggregate request and quota metrics. It opens toward the center of the display from the dashboard’s nearest corner, and the dashboard grows vertically away from that corner.

Use the language button immediately to the left of the pushpin to choose **System language**, **English**, or **Русский**. The default follows the Windows display language, with English used for system languages other than Russian. Your choice is saved between launches.

## Run from source

To have the Start menu shortcut build and run the current local source, configure it once with the .NET 10 SDK installed:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1 -FromSource
```

This also updates the sign-in command if startup is already enabled. Open **Codex Live Monitor** from Start after editing the source. A successful changed build replaces the running monitor. A failed build leaves the running monitor open. The shortcut uses this checkout and needs to be set up again if you move it.

```powershell
dotnet run --project .\TokenMonitor.csproj
dotnet run --project .\TokenMonitor.csproj -- --demo
```

`--demo` cycles through sample data every two seconds. Pass `--compact` to launch with just the widget. Exit a running copy from the tray before testing a different launch mode.

To generate the English demo screenshots used above, run:

```powershell
dotnet run --project .\TokenMonitor.csproj -- --demo --language en --preview details-demo.png
dotnet run --project .\TokenMonitor.csproj -- --demo --language en --preview compact-demo.png --compact
```

## Data and estimates

The monitor watches `%CODEX_HOME%\sessions`, or `%USERPROFILE%\.codex\sessions` when `CODEX_HOME` is unset. By default, it follows the most recently modified rollout log. Select a journal to keep the dashboard on a specific chat. Account history and global statistics also include archived sessions. The monitor reads model, token, and quota fields locally without uploading them or accessing credentials.

- **Context** shows input tokens from the latest recorded step and their share of the model's context window. Usage steps are events where cumulative token usage changed.
- **Quotas** use measurements across active and archived chats for the selected account. After a reset, the monitor waits for a new measurement. The five-hour pace uses at least two minutes of observations from the last 15 minutes within one reset window. A projected exhaustion time appears only if it precedes the reset.
- **Alerts** appear at 85% use of the five-hour quota, 80% context occupancy, or when uncached input reaches at least 10,000 tokens and triples the median of the preceding 4–8 steps.
- **Requests** show the active request and up to ten recent requests in the selected chat. An asterisk marks an interruption or a missing end event. The rolling averages for the last 5 and 20 completed requests and the remaining-request estimate use account history across chats. A quota label such as `Requests left: ≈10` means approximately ten requests remain.
- **Quota change per request** uses the last measurement before the request and the last measurement during it, within one reset window. Measurements may come from different journals. Concurrent chats can contribute to the displayed change. The statistics and remaining-request estimate exclude overlapping measurement intervals.
- **Global statistics** group completed requests by the Codex CLI version recorded in the journal, model, and reasoning effort. They show the first and last request starts and linearly interpolated medians and P90s for duration, estimated credits, and internal calls.
- The monitor indexes `sessions` and `archived_sessions` under `CODEX_HOME` (default `~/.codex`). It stores completed requests, quota readings and journal offsets under `%LOCALAPPDATA%/CodexLiveMonitor/history-v1`. On subsequent launches it reads new or changed journal content and keeps previously indexed history after a source file is moved or removed.
- **Resource concentration** shows the share of estimated credits used by the costliest 10% and the share of total request time used by the longest 10%. It also shows the share of completed requests with more than 10 or 20 internal calls or lasting more than 3 or 5 minutes. Each top 10% count rounds up to a whole request. The credit share uses requests with a cost estimate and displays how many were priced.
- **Fresh-chat forecast** is approximate. It starts with the session's first input size plus 4,000 handoff tokens. The estimate uses a cold cache for the first call and projects call count, cache share, and output from the latest completed request on the same model.

Estimated cost uses [OpenAI's Standard credit rates](https://help.openai.com/en/articles/11481834-chatgpt-rate-card-business-enterpriseedu-credit-based-pricing) as a proxy. The estimate and the measured quota change are independent. Models without a configured rate display a dash.

To apply date-specific rates, create `%LOCALAPPDATA%\Codex Live Monitor\credit-rates.json` and restart the monitor. Rates are in credits per million tokens. The latest applicable entry wins, using the request's UTC start date. The bundled rates serve as a baseline for older requests.

```json
[
  {"model": "gpt-6.2-sol", "from": "2026-12-02", "input": 50, "cached": 2.5, "output": 250}
]
```
