using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace TokenMonitor;

sealed partial class MonitorWindow
{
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
            if ((widget?.IsVisible == true || detailsWindow?.IsVisible == true) && deadlines.Take(2).Any(t => t > now) &&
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
}
