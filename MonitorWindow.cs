using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using static TokenMonitor.MonitorVisuals;
using static TokenMonitor.UiText;

namespace TokenMonitor;

sealed class MonitorWindow
{
    private static readonly DateTimeOffset DemoTime = new(2026, 12, 2, 14, 0, 0, TimeSpan.FromHours(4));

    private readonly LogReader reader;
    private readonly JournalHistory history;
    private readonly GlobalStatistics globalStatistics;
    private GlobalUsage? global;
    private bool globalDirty = true;
    private DateTimeOffset nextHistoryRefresh;
    private readonly string sessions;
    private FileSystemWatcher? watcher;
    private int eventPending;
    private int watcherFailed;
    private bool dirty = true, redraw;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Forms.NotifyIcon? tray;
    private readonly Forms.ContextMenuStrip? trayMenu;
    private bool demo, busy;
    private DetailsWindow? detailsWindow;
    private CompactWidget? widget;
    private bool HasVisibleWindow => detailsWindow?.IsVisible == true || widget?.IsVisible == true;
    private int frame;
    private Snapshot? snapshot;
    private string? selectedJournal;
    private readonly JournalPicker journalPicker;
    private bool error;
    private bool checkingUpdates;

    [STAThread]
    private static void Main(string[] args)
    {
        int previewIndex = Array.IndexOf(args, "--preview");
        string? preview = previewIndex >= 0 && previewIndex + 1 < args.Length ? args[previewIndex + 1] : null;
        using var instance = preview is null
            ? new Mutex(false, @"Local\CodexLiveMonitor.Instance")
            : null;
        using var replace = preview is null
            ? new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\CodexLiveMonitor.Replace")
            : null;
        if (instance is not null && !AcquireInstance(instance, replace!)) return;

        int languageIndex = Array.IndexOf(args, "--language");
        string? previewLanguage = preview is not null && languageIndex >= 0 && languageIndex + 1 < args.Length
            ? args[languageIndex + 1] : null;
        UiText.Initialize(previewLanguage);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new MonitorWindow(args.Contains("--demo"), preview);
        app.Startup += async (_, _) => await window.Initialize(preview, args.Contains("--compact"));
        var registration = replace is null ? null : ThreadPool.RegisterWaitForSingleObject(
            replace, (_, _) => app.Dispatcher.BeginInvoke(() => app.Shutdown()), null, Timeout.Infinite, true);
        try { app.Run(); }
        finally
        {
            registration?.Unregister(null);
            instance?.ReleaseMutex();
        }
    }

    private static bool AcquireInstance(Mutex instance, EventWaitHandle replace)
    {
        // Retry the shutdown signal in case the previous owner is still setting up its dispatcher.
        long deadline = Environment.TickCount64 + 10_000;
        try
        {
            while (!instance.WaitOne(200))
            {
                if (Environment.TickCount64 >= deadline) return false;
                replace.Set();
            }
        }
        catch (AbandonedMutexException)
        {
            // The previous process exited without releasing the mutex.
        }
        replace.Reset();
        return true;
    }

    private MonitorWindow(bool demo, string? preview)
    {
        this.demo = demo;
        frame = preview is not null ? 9 : 4;
        string home = Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } configured
            ? configured : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        sessions = Path.Combine(home, "sessions");
        reader = new(sessions);
        history = new(home, reader, new LogReader(Path.Combine(home, "archived_sessions")));
        globalStatistics = new(history);
        journalPicker = new(sessions, reader);

        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            if (demo) frame = (frame + 1) % 12;
            if (!demo && (watcher is null || Volatile.Read(ref watcherFailed) != 0 || error))
            {
                EnsureWatcher();
                dirty = true;
                globalDirty = true;
            }
            redraw |= !dirty;
            await Refresh();
        };
        if (preview is not null) return;

        var menu = trayMenu = new Forms.ContextMenuStrip();
        menu.Items.Add("", null, async (_, _) =>
        {
            if (widget!.IsVisible)
            {
                widget.Hide();
                Schedule();
            }
            else
            {
                widget.Show();
                redraw = true;
                await Refresh();
            }
        });
        menu.Items.Add("", null, (_, _) => ShowDetails());
        menu.Items.Add("", null, async (_, _) => await SwitchSource());
        menu.Items.Add("", null, (_, _) => Application.Current.Shutdown());
        if (ReleaseUpdates.Enabled)
        {
            menu.Items.Insert(3, new Forms.ToolStripMenuItem("", null, async (_, _) => await CheckUpdates(interactive: true)));
        }
        UpdateTrayLanguage();
        var iconStream = Application.GetResourceStream(IconUri).Stream;
        var trayIcon = new System.Drawing.Icon(iconStream, 16, 16);
        tray = new Forms.NotifyIcon
        {
            Icon = trayIcon,
            Text = "Codex Live Monitor",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) ShowDetails();
        };
        Application.Current.Exit += (_, _) =>
        {
            timer.Stop();
            watcher?.Dispose();
            tray.Dispose();
            trayIcon.Dispose();
            iconStream.Dispose();
            menu.Dispose();
        };
    }

    private void UpdateTrayLanguage()
    {
        if (trayMenu is not { } menu) return;
        menu.Items[0].Text = T("ToggleWidget");
        menu.Items[1].Text = T("Details");
        menu.Items[2].Text = T("ToggleDemo");
        if (ReleaseUpdates.Enabled) menu.Items[3].Text = T("CheckUpdates");
        menu.Items[menu.Items.Count - 1].Text = T("Exit");
    }

    private async Task CheckUpdates(bool interactive)
    {
        if (checkingUpdates) return;
        checkingUpdates = true;
        try
        {
            var update = await ReleaseUpdates.Check();
            if (update is null)
            {
                if (interactive) MessageBox.Show(T("NoUpdates"), "Codex Live Monitor");
                return;
            }
            if (!interactive)
            {
                tray!.ShowBalloonTip(5000, "Codex Live Monitor", T("UpdateAvailable", update.Tag), Forms.ToolTipIcon.Info);
                return;
            }
            var prompt = update.InstallerName is null ? "OpenUpdatePage" : "InstallUpdate";
            if (MessageBox.Show(T(prompt, update.Tag), "Codex Live Monitor", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                return;
            if (update.InstallerName is null)
                using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(update.Page) { UseShellExecute = true })) { }
            else
            {
                await ReleaseUpdates.LaunchInstaller(update);
                Application.Current.Shutdown();
            }
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or
            IOException or UnauthorizedAccessException or System.Text.Json.JsonException or
            InvalidOperationException or KeyNotFoundException or System.ComponentModel.Win32Exception)
        {
            if (interactive) MessageBox.Show(T("UpdateFailed"), "Codex Live Monitor");
        }
        finally { checkingUpdates = false; }
    }

    private void ChangeLanguage(UiLanguage language)
    {
        if (language == LanguageChoice) return;
        SetLanguage(language);
        UpdateTrayLanguage();
        RenderCurrent();
    }

    private void RenderCurrent() => Build(demo ? DemoTime : DateTimeOffset.Now);

    private async Task Initialize(string? preview, bool compactOnly)
    {
        if (preview is null || compactOnly)
        {
            widget = new CompactWidget(preview is not null, () => ShowDetails(preview is not null));
            Build(demo ? DemoTime : DateTimeOffset.Now);
            widget.Show();
        }
        if (!compactOnly) ShowDetails(preview is not null, refresh: false);
        else if (preview is null) EnsureWatcher();
        await Refresh();
        if (preview is null)
        {
            if (ReleaseUpdates.Enabled) _ = CheckUpdates(interactive: false);
            return;
        }

        var target = (FrameworkElement)(compactOnly ? widget!.Content : detailsWindow!.Content);
        target.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)target.ActualWidth, (int)target.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(target);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(preview)) png.Save(file);
        Application.Current.Shutdown();
    }

    private void EnsureWatcher()
    {
        if (Interlocked.Exchange(ref watcherFailed, 0) == 0 && watcher is not null) return;
        watcher?.Dispose();
        watcher = null;
        if (!Directory.Exists(sessions)) return;
        try
        {
            watcher = new FileSystemWatcher(sessions, "rollout-*.jsonl")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            watcher.Changed += (_, e) => OnLogChange(e.FullPath);
            watcher.Created += (_, e) => OnLogChange(e.FullPath);
            watcher.Deleted += (_, _) => OnLogChange();
            watcher.Renamed += (_, e) => OnLogChange(e.FullPath);
            watcher.Error += (_, _) =>
            {
                Interlocked.Exchange(ref watcherFailed, 1);
                OnLogChange();
            };
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            watcher?.Dispose();
            watcher = null;
        }
    }

    private void OnLogChange(string? path = null)
    {
        if (path is not null) history.Changed(path);
        if (Interlocked.Exchange(ref eventPending, 1) != 0) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref eventPending, 0);
            dirty = true;
            globalDirty = true;
            if (!demo && (!timer.IsEnabled || timer.Interval > TimeSpan.FromMilliseconds(350)))
                Schedule();
        });
    }

    private async Task SwitchSource()
    {
        demo = !demo;
        globalDirty = true;
        frame = 4;
        snapshot = null;
        dirty = true;
        redraw = true;
        await Refresh();
    }

    private async Task Refresh()
    {
        if (busy || !HasVisibleWindow) return;
        busy = true;
        bool useDemo = demo;
        string? journal = selectedJournal;
        var now = useDemo ? DemoTime : DateTimeOffset.Now;
        var previous = snapshot;
        var previousGlobal = global;
        var previousError = error;
        try
        {
            if (useDemo) snapshot = Demo.Create(frame, now);
            else
            {
                var previousLatest = history.LatestSessionPath;
                if (globalDirty || now >= nextHistoryRefresh)
                {
                    globalDirty = false;
                    global = await Task.Run(() => globalStatistics.Refresh(now));
                    dirty |= now >= nextHistoryRefresh || previousLatest != history.LatestSessionPath;
                    if (now >= nextHistoryRefresh) nextHistoryRefresh = now + JournalHistory.ReconcileInterval;
                }
                if (dirty)
                {
                    dirty = false;
                    var path = journal ?? history.LatestSessionPath;
                    var result = path is null ? null : await Task.Run(() => reader.Refresh(path));
                    if (demo == useDemo && journal == selectedJournal) snapshot = result;
                }
            }
            error = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = true;
            globalDirty = true;
        }
        finally { busy = false; }

        if (demo != useDemo || journal != selectedJournal) { await Refresh(); return; }
        if (HasVisibleWindow && (redraw || previous != snapshot || previousGlobal != global || previousError != error))
        {
            redraw = false;
            Build(now);
        }
        Schedule();
    }

    private void Schedule()
    {
        timer.Stop();
        if (!HasVisibleWindow || tray is null) return;
        var now = DateTimeOffset.Now;
        TimeSpan? delay = null;
        if (demo) delay = TimeSpan.FromSeconds(2);
        else if (dirty || (globalDirty && !error)) delay = TimeSpan.FromMilliseconds(350);
        else if (error) delay = TimeSpan.FromSeconds(2);
        else if (watcher is null) delay = TimeSpan.FromMinutes(1);
        else if (DisplaySnapshot() is { Quota: { } quota } current)
        {
            var deadlines = new[]
            {
                quota.Five is { } five ? DateTimeOffset.FromUnixTimeSeconds(five.Resets) : now,
                quota.Week is { } week ? DateTimeOffset.FromUnixTimeSeconds(week.Resets) : now,
                detailsWindow is not null && current.Rate(now) is not null
                    ? current.Quotas.First(p => p.Time >= now.AddMinutes(-15) &&
                        p.Five?.Resets == quota.Five?.Resets && p.Five!.Used <= quota.Five!.Used).Time.AddMinutes(15)
                    : now
            };
            var next = deadlines.Where(t => t > now).DefaultIfEmpty(now).Min();
            if (next > now) delay = next - now + TimeSpan.FromMilliseconds(100);
            if (detailsWindow?.IsVisible == true && deadlines.Take(2).Any(t => t > now) &&
                delay > TimeSpan.FromMinutes(1))
                delay = TimeSpan.FromMinutes(1);
        }
        if (!demo && !error)
        {
            var historyDelay = nextHistoryRefresh - now;
            if (delay is null || historyDelay < delay) delay = historyDelay;
        }
        if (delay is not { } interval) return;
        timer.Interval = interval > TimeSpan.Zero ? interval : TimeSpan.FromMilliseconds(1);
        timer.Start();
    }

    private Snapshot? DisplaySnapshot()
    {
        if (demo || snapshot is not { } local || global?.Accounts.GetValueOrDefault(local.Account) is not { } account)
            return snapshot;
        return local with
        {
            Quotas = account.Quotas,
            AccountUsage = account,
            Requests = local.Requests with
            {
                Active = local.Requests.Active is { } active ? account.Timeline.WithBaseline(active) : null,
                Finished = local.Requests.Finished.Select(account.Timeline.WithBaseline).ToArray()
            }
        };
    }

    private void Build(DateTimeOffset now)
    {
        var current = DisplaySnapshot();
        widget?.Render(current, now, error);
        if (detailsWindow is not { } details || journalPicker.IsOpen || details.IsLanguageMenuOpen) return;

        details.Render(current, now, error, demo, selectedJournal, demo ? null : global, SwitchSource,
            anchor => journalPicker.Open(anchor, details, demo, selectedJournal, SelectJournal,
                RenderCurrent));
    }

    private async Task SelectJournal(string? path)
    {
        if (!demo && selectedJournal == path) return;
        selectedJournal = path;
        demo = false;
        snapshot = null;
        error = false;
        dirty = true;
        redraw = true;
        EnsureWatcher();
        await Refresh();
    }

    private void ShowDetails(bool preview = false, bool refresh = true)
    {
        if (detailsWindow is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        var details = new DetailsWindow(preview);
        detailsWindow = details;
        details.LanguageSelected += ChangeLanguage;
        details.LanguageMenuClosed += RenderCurrent;
        details.Closed += (_, _) =>
        {
            detailsWindow = null;
            Schedule();
        };
        Build(demo ? DemoTime : DateTimeOffset.Now);
        details.Show();
        Schedule();
        if (!preview && !demo)
        {
            EnsureWatcher();
            dirty = true;
            globalDirty = true;
        }
        if (refresh) _ = Refresh();
    }
}
