# Codex Live Monitor

Codex Live Monitor is a Windows dashboard for tracking context usage, token history, recent requests, and remaining five-hour and weekly quotas. It also estimates how much a fresh chat might save.

![Compact widget](compact-demo.png)

![Dashboard](details-demo.png)

## Install on Windows

On Windows x64 or Arm64, run the installer from the project directory with the .NET 10 SDK installed.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1
```

The installer publishes a self-contained executable and installs it under `%LOCALAPPDATA%\Programs\Codex Live Monitor`. The installed app runs without a separate .NET installation. The portable build is also available under `bin\publish\<runtime>\TokenMonitor.exe`.

Search for **Codex Live Monitor** in Start. Right-click the result and select **Pin to Start** or **Pin to taskbar**, depending on where you want it. The Start menu shortcut opens the dashboard. Launching the app again while it is running brings the existing dashboard forward.

To start automatically when you sign in, open the dashboard and select **Start at Windows sign-in**. This setting applies to your Windows account. At sign-in, the dashboard opens and adds a tray icon. Clear the checkbox to disable startup.

To update the installed copy, exit from the tray menu and rerun the installer.

## Controls

- Click the widget to open the dashboard, or drag it to move it. Its position is saved between runs. On first launch it sits 60 pixels from the left edge and 10 pixels above the bottom of the primary work area.
- Closing the dashboard leaves the widget and tray icon running. The tray menu can show or hide the widget, switch data sources, or quit.
- The pushpin toggles whether the dashboard stays above other windows. It is enabled by default.
- **DEMO** appears when sample data is active. Click it to return to session logs.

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

The monitor watches `%CODEX_HOME%\sessions`, or `%USERPROFILE%\.codex\sessions` when `CODEX_HOME` is unset. It follows the most recently modified rollout log and may switch sessions when multiple chats are active. It reads model, token, and quota fields locally without sending network requests or accessing credentials.

- **Context** shows input tokens from the latest recorded step and their share of the model's context window. Usage steps are events where cumulative token usage changed.
- **Quotas** show the remaining share from the latest recorded snapshots. Once a quota resets, it shows a dash until a new snapshot arrives. The pace estimate uses up to 15 minutes of snapshots within the same quota window and requires at least two minutes of observations.
- **Alerts** appear at 85% use of the five-hour quota, 80% context occupancy, or when uncached input reaches at least 10,000 tokens and triples the median of the preceding 4–8 steps.
- **Requests** include the active request and up to ten recent requests. Counts are based on recorded usage changes. An asterisk marks an interruption or a missing end event. Weighted usage is uncached input × 1 + cached input × 0.1 + output × 4, in input-token equivalents.
- **Quota change per request** compares the last snapshot during the request with a snapshot from up to 15 minutes before it started, provided both share a reset time. Other concurrent sessions may also contribute to the change.
- **Fresh-chat forecast** compares the latest successfully completed request with a new chat on the same model. It starts with the session's first input size plus 4,000 handoff tokens and assumes a cold cache for the first call. Later calls use the comparable request's call count, cache share, and total output.
