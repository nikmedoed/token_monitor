using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static TokenMonitor.UiText;

namespace TokenMonitor;

record JournalRequest(string Id, string Version, RequestSummary Summary, DateTimeOffset? QuotaBaseline,
    DateTimeOffset FiveTime, DateTimeOffset WeekTime);

sealed class GlobalStatistics(LogReader journals, LogReader archivedJournals)
{
    private sealed class Journal
    {
        public Dictionary<string, JournalRequest> Completed { get; } = new();
        public LogReader Reader { get; }

        public Journal() => Reader = new("", Completed);
    }

    private readonly Dictionary<string, Journal> indexed = new(StringComparer.OrdinalIgnoreCase);

    public GlobalVersionStatistics[] Refresh()
    {
        var files = journals.Files().Concat(archivedJournals.Files()).ToArray();
        var paths = files.Select(file => file.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in indexed.Keys.Where(path => !paths.Contains(path)).ToArray())
            indexed.Remove(path);

        foreach (var file in files)
        {
            try
            {
                if (!indexed.TryGetValue(file.FullName, out var journal))
                    indexed.Add(file.FullName, journal = new Journal());
                journal.Reader.Refresh(file.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // Forked journals can contain copies of turns from an older journal.
        var requests = indexed.OrderBy(item => Path.GetFileName(item.Key), StringComparer.Ordinal)
            .SelectMany(item => item.Value.Completed.Values).DistinctBy(request => request.Id);
        return Summarize(requests);
    }

    public static GlobalVersionStatistics[] Summarize(IEnumerable<JournalRequest> source)
    {
        var requests = source.ToArray();
        var five = QuotaByVersion(ComparableQuotas(requests, weekly: false));
        var week = QuotaByVersion(ComparableQuotas(requests, weekly: true));
        return requests.GroupBy(request => request.Version).OrderByDescending(group => group.Max(r => r.Summary.End))
            .Select(group => new GlobalVersionStatistics(group.Key, group.Count(),
                group.Average(r => r.Summary.Calls), group.Average(r => (r.Summary.End - r.Summary.Start).TotalSeconds),
                five.GetValueOrDefault(group.Key), week.GetValueOrDefault(group.Key))).ToArray();
    }

    private static IEnumerable<(JournalRequest Request, double Delta)> ComparableQuotas(JournalRequest[] requests, bool weekly)
    {
        var candidates = requests.Where(r => r.QuotaBaseline is not null &&
            (weekly ? r.Summary.Week : r.Summary.Five) is not null);
        foreach (var window in candidates.GroupBy(r => weekly ? r.Summary.WeekReset : r.Summary.FiveReset))
        {
            var ordered = window.OrderBy(r => r.QuotaBaseline).ToArray();
            var previousEnd = DateTimeOffset.MinValue;
            for (int i = 0; i < ordered.Length; i++)
            {
                var request = ordered[i];
                var end = weekly ? request.WeekTime : request.FiveTime;
                // Account-wide quota deltas can include other turns during a measurement.
                if (end > request.QuotaBaseline && request.QuotaBaseline >= previousEnd &&
                    (i == ordered.Length - 1 || ordered[i + 1].QuotaBaseline >= end))
                    yield return (request, (weekly ? request.Summary.Week : request.Summary.Five)!.Value);
                if (end > previousEnd) previousEnd = end;
            }
        }
    }

    private static Dictionary<string, GlobalQuotaStatistics> QuotaByVersion(
        IEnumerable<(JournalRequest Request, double Delta)> samples) =>
        samples.GroupBy(sample => sample.Request.Version).ToDictionary(group => group.Key, group =>
        {
            var timed = group.Where(sample => sample.Request.Summary.End > sample.Request.Summary.Start).ToArray();
            double hours = timed.Sum(sample => (sample.Request.Summary.End - sample.Request.Summary.Start).TotalHours);
            return new GlobalQuotaStatistics(group.Count(), group.Average(sample => sample.Delta),
                hours > 0 ? timed.Sum(sample => sample.Delta) / hours : null);
        });
}

record GlobalQuotaStatistics(int Count, double PerRequest, double? PerHour)
{
    public string Text(string window) => T("GlobalQuota", window,
        PerRequest.ToString("0.###", FormattingCulture), PerHour?.ToString("0.###", FormattingCulture) ?? "—", Count);
}

record GlobalVersionStatistics(string Version, int Count, double Calls, double Seconds,
    GlobalQuotaStatistics? Five, GlobalQuotaStatistics? Week);
