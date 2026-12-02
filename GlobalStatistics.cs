using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static TokenMonitor.UiText;

namespace TokenMonitor;

record JournalRequest(string Id, string Version, string Account, RequestSummary Summary);

sealed class QuotaTimeline(IEnumerable<Sample> samples)
{
    private readonly QuotaReading[] five = Read(samples, weekly: false);
    private readonly QuotaReading[] week = Read(samples, weekly: true);

    private static QuotaReading[] Read(IEnumerable<Sample> samples, bool weekly) => samples
        .Select(sample => (sample.Time, Limit: weekly ? sample.Week : sample.Five))
        .Where(sample => sample.Limit is not null)
        .Select(sample => new QuotaReading(sample.Time, sample.Limit!)).Distinct()
        .OrderBy(sample => sample.Time).ToArray();

    public RequestSummary WithBaseline(RequestSummary request) => request with
    {
        FiveBefore = Latest(Baseline(five, request.Start), request.FiveBefore),
        WeekBefore = Latest(Baseline(week, request.Start), request.WeekBefore)
    };

    private static QuotaReading? Latest(QuotaReading? indexed, QuotaReading? local) =>
        local is not null && (indexed is null || local.Time > indexed.Time) ? local : indexed;

    private static QuotaReading? Baseline(QuotaReading[] readings, DateTimeOffset start)
    {
        int low = 0, high = readings.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (readings[middle].Time < start) low = middle + 1;
            else high = middle;
        }
        return low > 0 ? readings[low - 1] : null;
    }

    public Sample[] Recent(DateTimeOffset now)
    {
        var latestFive = five.LastOrDefault();
        var latestWeek = week.LastOrDefault();
        if (latestFive is null && latestWeek is null) return [];
        var cutoff = now.AddMinutes(-15);
        var recent = five.Reverse().TakeWhile(sample => sample.Time >= cutoff).Reverse()
            .Select(sample => new Sample(sample.Time, null, null, 0, sample.Limit, null)).ToList();
        var time = latestFive?.Time ?? latestWeek!.Time;
        var latest = new Sample(time, null, null, 0, latestFive?.Limit, latestWeek?.Limit);
        if (recent.Count > 0) recent[^1] = latest;
        else recent.Add(latest);
        return recent.ToArray();
    }
}

record AccountUsage(QuotaTimeline Timeline, RequestSummary[] Recent, RequestSummary[] Comparable, Sample[] Quotas)
{
    public static double? MeanCost(RequestSummary[] recent, int count)
    {
        if (recent.Length < count) return null;
        var costs = recent.TakeLast(count).Select(request => request.Cost).OfType<double>().ToArray();
        return costs.Length == count ? costs.Average() : null;
    }
}

record GlobalUsage(GlobalVersionStatistics[] Versions, Dictionary<string, AccountUsage> Accounts,
    ResourceConcentration? Concentration);

record ResourceConcentration(int Count, int PricedCount, double? CreditShare, double? DurationShare,
    double OverTenCalls, double OverTwentyCalls, double OverThreeMinutes, double OverFiveMinutes)
{
    public static ResourceConcentration? From(JournalRequest[] requests)
    {
        if (requests.Length == 0) return null;
        var summaries = requests.Select(request => request.Summary).ToArray();
        var costs = summaries.Where(request => request.Calls > 0).Select(request => request.Cost).OfType<double>().ToArray();
        var seconds = summaries.Select(request => (request.End - request.Start).TotalSeconds).ToArray();
        return new(summaries.Length, costs.Length, TopDecileShare(costs), TopDecileShare(seconds),
            Share(summaries.Count(request => request.Calls > 10)),
            Share(summaries.Count(request => request.Calls > 20)),
            Share(seconds.Count(duration => duration > 180)),
            Share(seconds.Count(duration => duration > 300)));

        double Share(int count) => count / (double)summaries.Length;
    }

    private static double? TopDecileShare(double[] values)
    {
        double total = values.Sum();
        int count = (int)Math.Ceiling(values.Length / 10.0);
        return total > 0 ? values.OrderDescending().Take(count).Sum() / total : null;
    }
}

sealed class GlobalStatistics(LogReader journals, LogReader archivedJournals)
{
    private sealed class Journal
    {
        public Dictionary<string, JournalRequest> Completed { get; } = new();
        public List<Sample> Quotas { get; } = new();
        public LogReader Reader { get; }

        public Journal() => Reader = new("", Completed, Quotas);
    }

    private readonly Dictionary<string, Journal> indexed = new(StringComparer.OrdinalIgnoreCase);

    public GlobalUsage Refresh(DateTimeOffset now)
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

        var timelines = indexed.Values.GroupBy(journal => journal.Reader.Account).ToDictionary(
            group => group.Key, group => new QuotaTimeline(group.SelectMany(journal => journal.Quotas)));

        // Forked journals can contain copies of turns from an older journal.
        var requests = indexed.OrderBy(item => Path.GetFileName(item.Key), StringComparer.Ordinal)
            .SelectMany(item => item.Value.Completed.Values).DistinctBy(request => (request.Account, request.Id))
            .Select(request => request with { Summary = timelines[request.Account].WithBaseline(request.Summary) }).ToArray();
        var five = ComparableQuotas(requests, weekly: false).ToArray();
        var week = ComparableQuotas(requests, weekly: true).ToArray();
        var fiveIds = five.Select(r => (r.Account, r.Id)).ToHashSet();
        var weekIds = week.Select(r => (r.Account, r.Id)).ToHashSet();
        var byAccount = requests.ToLookup(r => r.Account);
        var accounts = timelines.ToDictionary(item => item.Key, item =>
        {
            var recent = byAccount[item.Key].Where(r => r.Summary.Calls > 0)
                .OrderBy(r => r.Summary.End).TakeLast(20).ToArray();
            var comparable = byAccount[item.Key].Where(r => r.Summary.Calls > 0 &&
                (fiveIds.Contains((r.Account, r.Id)) || weekIds.Contains((r.Account, r.Id))))
                .OrderBy(r => r.Summary.End).GroupBy(r => r.Summary.Model).SelectMany(group => group.TakeLast(20));
            return new AccountUsage(item.Value, recent.Select(r => r.Summary).ToArray(), comparable.Select(r => r.Summary with
            {
                FiveBefore = fiveIds.Contains((r.Account, r.Id)) ? r.Summary.FiveBefore : null,
                WeekBefore = weekIds.Contains((r.Account, r.Id)) ? r.Summary.WeekBefore : null
            }).ToArray(), item.Value.Recent(now));
        });
        return new(Summarize(requests, five, week), accounts, ResourceConcentration.From(requests));
    }

    private static (string Version, string Model, string Effort) Group(JournalRequest request) =>
        (request.Version, request.Summary.Model, request.Summary.Effort);

    private static GlobalVersionStatistics[] Summarize(JournalRequest[] requests, JournalRequest[] five, JournalRequest[] week)
    {
        var fiveGroups = five.ToLookup(Group);
        var weekGroups = week.ToLookup(Group);
        return requests.GroupBy(Group).OrderByDescending(group => group.Max(r => r.Summary.Start))
            .Select(group => new GlobalVersionStatistics(group.Key.Version, group.Key.Model, group.Key.Effort, group.Count(),
                group.Min(r => r.Summary.Start), group.Max(r => r.Summary.Start),
                Percentiles.From(group.Select(r => (double)r.Summary.Calls)),
                Percentiles.From(group.Select(r => (r.Summary.End - r.Summary.Start).TotalSeconds)),
                Percentiles.From(group.Where(r => r.Summary.Calls > 0).Select(r => r.Summary.Cost).OfType<double>()),
                QuotaStatistics(fiveGroups[group.Key], false), QuotaStatistics(weekGroups[group.Key], true))).ToArray();
    }

    private static IEnumerable<JournalRequest> ComparableQuotas(JournalRequest[] requests, bool weekly)
    {
        var candidates = requests.Where(r => (weekly ? r.Summary.Week : r.Summary.Five) is not null);
        foreach (var window in candidates.GroupBy(r => (r.Account, After(r).Limit.Resets)))
        {
            var ordered = window.OrderBy(r => Before(r).Time).ToArray();
            var previousEnd = DateTimeOffset.MinValue;
            for (int i = 0; i < ordered.Length; i++)
            {
                var request = ordered[i];
                var end = After(request).Time;
                // Overlapping account-wide measurements cannot be attributed to a single turn.
                if (Before(request).Time >= previousEnd &&
                    (i == ordered.Length - 1 || Before(ordered[i + 1]).Time >= end))
                    yield return request;
                if (end > previousEnd) previousEnd = end;
            }
        }

        QuotaReading Before(JournalRequest r) => (weekly ? r.Summary.WeekBefore : r.Summary.FiveBefore)!;
        QuotaReading After(JournalRequest r) => (weekly ? r.Summary.WeekAfter : r.Summary.FiveAfter)!;
    }

    private static GlobalQuotaStatistics? QuotaStatistics(IEnumerable<JournalRequest> requests, bool weekly)
    {
        var samples = requests.Select(r => (r.Summary, Delta: (weekly ? r.Summary.Week : r.Summary.Five)!.Value)).ToArray();
        if (samples.Length == 0) return null;
        var timed = samples.Where(sample => sample.Summary.End > sample.Summary.Start).ToArray();
        double hours = timed.Sum(sample => (sample.Summary.End - sample.Summary.Start).TotalHours);
        return new(samples.Length, samples.Average(sample => sample.Delta),
            hours > 0 ? timed.Sum(sample => sample.Delta) / hours : null);
    }
}

record Percentiles(double Median, double P90)
{
    public static Percentiles? From(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? null : new(At(.5), At(.9));

        double At(double fraction)
        {
            double position = fraction * (sorted.Length - 1);
            int lower = (int)position, upper = (int)Math.Ceiling(position);
            return sorted[lower] + (sorted[upper] - sorted[lower]) * (position - lower);
        }
    }
}

record GlobalQuotaStatistics(int Count, double PerRequest, double? PerHour)
{
    public string Text(string window) => T("GlobalQuota", window,
        PerRequest.ToString("0.###", FormattingCulture), PerHour?.ToString("0.###", FormattingCulture) ?? "—", Count);
}

record GlobalVersionStatistics(string Version, string Model, string Effort, int Count,
    DateTimeOffset First, DateTimeOffset Last, Percentiles? Calls, Percentiles? Seconds, Percentiles? Cost,
    GlobalQuotaStatistics? Five, GlobalQuotaStatistics? Week);
