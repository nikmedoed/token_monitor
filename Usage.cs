using System;
using System.Linq;

namespace TokenMonitor;

enum UsageAlert { AwaitingUsage, HighQuotaUsage, HighContext, InputSpike }

record Usage(long Input, long Cached, long Output, long Reasoning, long Total);
record Limit(double Used, long Resets);
record Sample(DateTimeOffset Time, Usage? Last, Usage? Total, long Window, Limit? Five, Limit? Week);
record Snapshot(string Model, string Effort, Sample[] Calls, Sample[] Quotas, long CallCount, RequestHistory Requests, string Version = "", string Account = "")
{
    public AccountUsage? AccountUsage { get; init; }

    public double? RemainingRequests(double? remaining, Limit? limit, bool weekly) =>
        RequestHistory.RemainingRequests(AccountUsage?.Comparable ?? Requests.RecentCompleted, remaining, limit, weekly, Model);

    public Sample? Latest => Calls.LastOrDefault();
    public Sample? Quota => Quotas.LastOrDefault();

    public double? MinutesUntilLimit(DateTimeOffset now)
    {
        if (Quota?.Five is not { } five || Rate(now) is not double rate || rate <= 0) return null;
        double minutes = Math.Max(0, 100 - five.Used) / rate;
        return minutes < (DateTimeOffset.FromUnixTimeSeconds(five.Resets) - now).TotalMinutes ? minutes : null;
    }

    public double? Rate(DateTimeOffset now)
    {
        if (Quota?.Five is not { } current || Quota.Time < now.AddMinutes(-15) ||
            current.Resets <= now.ToUnixTimeSeconds()) return null;
        var first = Quotas.FirstOrDefault(p => p.Time >= now.AddMinutes(-15) &&
            p.Five?.Resets == current.Resets && p.Five.Used <= current.Used);
        if (first is null) return null;
        double minutes = (Quota.Time - first.Time).TotalMinutes;
        return minutes >= 2 ? (current.Used - first.Five!.Used) / minutes : null;
    }

    public UsageAlert? Alert(DateTimeOffset now)
    {
        if (Quota?.Five is { Used: >= 85 } five && five.Resets > now.ToUnixTimeSeconds())
            return UsageAlert.HighQuotaUsage;
        if (Latest?.Last is not { } last) return UsageAlert.AwaitingUsage;
        if (Latest.Window > 0 && last.Input >= Latest.Window * .8)
            return UsageAlert.HighContext;
        var previous = Calls.SkipLast(1).TakeLast(8)
            .Select(p => Math.Max(0, p.Last!.Input - p.Last.Cached)).Order().ToArray();
        long uncached = last.Input - last.Cached;
        if (previous.Length >= 4 && uncached >= 10000 && uncached >= 3d * previous[previous.Length / 2])
            return UsageAlert.InputSpike;
        return null;
    }
}
