using System;
using System.Collections.Generic;
using System.Linq;

namespace TokenMonitor;

enum RequestStatus { Completed, Active, Aborted, MissingEnd }

record RequestSummary(DateTimeOffset Start, DateTimeOffset End, string Model, long Calls,
    double InputCost, long Input, long Cached, long Output, double? Five, double? Week, RequestStatus Status,
    long? FiveReset, long? WeekReset, double? HistoryCost)
{
    public double Cost => InputCost + Output * 4d;
}

record RequestHistory(RequestSummary? Active, RequestSummary[] Finished, RequestSummary[] RecentCompleted, long FreshInput, string FreshModel)
{
    public const int HandoffTokens = 4000;

    public (double Current, double Fresh, double Warm)? Forecast()
    {
        var reference = RecentCompleted.LastOrDefault();
        if (reference is null || FreshInput <= 0 || FreshModel.Length == 0 ||
            reference.Model != FreshModel || (Active is { } active && active.Model != FreshModel)) return null;
        long input = FreshInput + HandoffTokens;
        double cachedShare = reference.Input > 0 ? Math.Clamp(reference.Cached / (double)reference.Input, 0, 1) : 0;
        double warmInput = input * (1 - .9 * cachedShare);
        double warm = reference.Calls * warmInput + reference.Output * 4d;
        return (reference.Cost, warm + input - warmInput, warm);
    }
    public double? MeanCost(int count) => RecentCompleted.Length >= count
        ? RecentCompleted.TakeLast(count).Average(request => request.Cost) : null;

    public double? HistoryShare()
    {
        var comparable = RecentCompleted.Where(request => request.HistoryCost is not null).ToArray();
        double cost = comparable.Sum(request => request.Cost);
        return cost > 0 ? comparable.Sum(request => request.HistoryCost!.Value) / cost : null;
    }

    public double? RemainingRequests(double? remaining, Limit? limit, bool weekly, string model)
    {
        if (remaining is null || limit is null || model.Length == 0) return null;
        if (remaining <= 0) return 0;

        var deltas = RecentCompleted
            .Where(request => request.Model == model &&
                (weekly ? request.WeekReset : request.FiveReset) == limit.Resets)
            .Select(request => weekly ? request.Week : request.Five)
            .OfType<double>().Order().ToArray();
        if (deltas.Length < 3) return null;
        double median = (deltas[(deltas.Length - 1) / 2] + deltas[deltas.Length / 2]) / 2;
        return median > 0 ? Math.Floor(remaining.Value / median) : null;
    }

}

sealed class RequestTracker(Action<string, RequestSummary, DateTimeOffset?, DateTimeOffset, DateTimeOffset>? onCompleted = null)
{
    private readonly Queue<RequestSummary> finished = new();
    private readonly Queue<RequestSummary> recentCompleted = new();
    private string? id;
    private DateTimeOffset start, progress;
    private long calls, input, cached, output, freshInput;
    private string freshModel = "", model = "";
    private double historyCost;
    private bool baselineEligible = true;
    private Sample? before;
    private Limit? five, week;
    private DateTimeOffset fiveTime, weekTime;

    public void Start(string turnId, DateTimeOffset time, Sample? quota, string currentModel)
    {
        if (id == turnId) return;
        if (id is not null) End(id, progress, RequestStatus.MissingEnd);
        id = turnId;
        start = progress = time;
        calls = input = cached = output = 0;
        historyCost = 0;
        model = currentModel;
        before = quota is not null && quota.Time <= time && quota.Time >= time.AddMinutes(-15) ? quota : null;
        five = week = null;
    }

    public void SetModel(string? turnId, string value)
    {
        if (id is not null && (turnId is null || id == turnId))
            model = calls == 0 || model == value ? value : "";
    }

    public void Observe(Sample sample, bool newCall)
    {
        if (newCall && sample.Last is { } usage)
        {
            if (baselineEligible)
            {
                if (id is not null) (freshInput, freshModel) = (usage.Input, model);
                baselineEligible = false;
            }

            if (id is not null)
            {
                calls++;
                input += usage.Input;
                long cachedInput = Math.Clamp(usage.Cached, 0, Math.Max(0, usage.Input));
                cached += cachedInput;
                if (freshInput > 0 && usage.Input > freshInput && model == freshModel && model.Length > 0)
                    historyCost += (usage.Input - freshInput) * (1 - .9 * cachedInput / usage.Input);
                output += usage.Output;
            }
        }
        if (id is null) return;
        if (sample.Time > progress) progress = sample.Time;
        if (sample.Five is not null) (five, fiveTime) = (sample.Five, sample.Time);
        if (sample.Week is not null) (week, weekTime) = (sample.Week, sample.Time);
    }

    public bool End(string turnId, DateTimeOffset time, RequestStatus status)
    {
        if (id != turnId) return false;
        var request = Summary(time, status);
        finished.Enqueue(request);
        if (status == RequestStatus.Completed) onCompleted?.Invoke(turnId, request, before?.Time, fiveTime, weekTime);
        if (status == RequestStatus.Completed && request.Calls > 0)
        {
            recentCompleted.Enqueue(request);
            if (recentCompleted.Count > 20) recentCompleted.Dequeue();
        }
        if (finished.Count > 10) finished.Dequeue();
        id = null;
        return true;
    }

    public RequestHistory History() =>
        new(id is null ? null : Summary(progress, RequestStatus.Active), finished.ToArray(), recentCompleted.ToArray(), freshInput, freshModel);

    private RequestSummary Summary(DateTimeOffset time, RequestStatus status) =>
        new(start, time < start ? start : time, model, calls, input - .9 * cached, input, cached, output,
            Delta(before?.Five, five), Delta(before?.Week, week), status, five?.Resets, week?.Resets,
            freshInput > 0 && model.Length > 0 && model == freshModel ? historyCost : null);

    private static double? Delta(Limit? before, Limit? after) =>
        before is not null && after is not null && before.Resets == after.Resets && after.Used >= before.Used
            ? after.Used - before.Used : null;
}
