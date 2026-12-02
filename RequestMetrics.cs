using System;
using System.Collections.Generic;
using System.Linq;

namespace TokenMonitor;

enum RequestStatus { Completed, Active, Aborted, MissingEnd }

record QuotaReading(DateTimeOffset Time, Limit Limit);

record RequestSummary(DateTimeOffset Start, DateTimeOffset End, string Model, string Effort, long Calls,
    long Input, long Cached, long Output, QuotaReading? FiveAfter, QuotaReading? WeekAfter, RequestStatus Status,
    double? HistoryCost)
{
    public double? Cost => CreditRates.At(Model, Start)?.Estimate(Input, Cached, Output);
    public double? Five => Delta(FiveBefore, FiveAfter);
    public double? Week => Delta(WeekBefore, WeekAfter);
    public QuotaReading? FiveBefore { get; init; }
    public QuotaReading? WeekBefore { get; init; }

    private static double? Delta(QuotaReading? before, QuotaReading? after) =>
        before is not null && after is not null && before.Time < after.Time &&
        before.Limit.Resets == after.Limit.Resets && after.Limit.Used >= before.Limit.Used
            ? after.Limit.Used - before.Limit.Used : null;
}

record RequestHistory(RequestSummary? Active, RequestSummary[] Finished, RequestSummary[] RecentCompleted, long FreshInput, string FreshModel)
{
    public const int HandoffTokens = 4000;

    public (double Current, double Fresh, double Warm)? Forecast()
    {
        var reference = RecentCompleted.LastOrDefault();
        if (reference is null || FreshInput <= 0 || FreshModel.Length == 0 ||
            reference.Model != FreshModel || reference.Cost is not { } cost ||
            CreditRates.At(FreshModel, reference.Start) is not { } rate || (Active is { } active && active.Model != FreshModel)) return null;
        long input = FreshInput + HandoffTokens;
        double cachedShare = reference.Input > 0 ? Math.Clamp(reference.Cached / (double)reference.Input, 0, 1) : 0;
        double warmInput = rate.Estimate(input, input * cachedShare, 0);
        double warm = reference.Calls * warmInput + rate.Estimate(0, 0, reference.Output);
        return (cost, warm + rate.Estimate(input, 0, 0) - warmInput, warm);
    }

    public double? HistoryShare()
    {
        var comparable = RecentCompleted.Where(request => request.HistoryCost is not null).ToArray();
        double cost = comparable.Sum(request => request.Cost ?? 0);
        return cost > 0 ? comparable.Sum(request => request.HistoryCost!.Value) / cost : null;
    }

    public static double? RemainingRequests(RequestSummary[] recent, double? remaining, Limit? limit, bool weekly, string model)
    {
        if (remaining is null || limit is null || model.Length == 0) return null;
        if (remaining <= 0) return 0;

        var deltas = recent
            .Where(request => request.Model == model &&
                (weekly ? request.WeekAfter : request.FiveAfter)?.Limit.Resets == limit.Resets)
            .Select(request => weekly ? request.Week : request.Five)
            .OfType<double>().Order().ToArray();
        if (deltas.Length < 3) return null;
        double median = (deltas[(deltas.Length - 1) / 2] + deltas[deltas.Length / 2]) / 2;
        return median > 0 ? Math.Floor(remaining.Value / median) : null;
    }
}

record RequestCheckpoint(string? Id, DateTimeOffset Start, DateTimeOffset Progress, long Calls,
    long Input, long Cached, long Output, long FreshInput, string FreshModel, string Model, string Effort,
    double HistoryCost, bool BaselineEligible, Sample? Before, QuotaReading? Five, QuotaReading? Week);

sealed class RequestTracker(Action<string, RequestSummary>? onCompleted = null)
{
    private readonly Queue<RequestSummary> finished = new();
    private readonly Queue<RequestSummary> recentCompleted = new();
    private string? id;
    private DateTimeOffset start, progress;
    private long calls, input, cached, output, freshInput;
    private string freshModel = "", model = "", effort = "";
    private double historyCost;
    private bool baselineEligible = true;
    private Sample? before;
    private QuotaReading? five, week;

    public RequestCheckpoint Checkpoint() => new(id, start, progress, calls, input, cached, output,
        freshInput, freshModel, model, effort, historyCost, baselineEligible, before, five, week);

    public void Restore(RequestCheckpoint state)
    {
        (id, start, progress) = (state.Id, state.Start, state.Progress);
        (calls, input, cached, output) = (state.Calls, state.Input, state.Cached, state.Output);
        (freshInput, freshModel, model, effort) = (state.FreshInput, state.FreshModel, state.Model, state.Effort);
        (historyCost, baselineEligible, before, five, week) =
            (state.HistoryCost, state.BaselineEligible, state.Before, state.Five, state.Week);
    }

    public void Start(string turnId, DateTimeOffset time, Sample? quota, string currentModel, string currentEffort = "")
    {
        if (id == turnId) return;
        if (id is not null) End(id, progress, RequestStatus.MissingEnd);
        id = turnId;
        start = progress = time;
        calls = input = cached = output = 0;
        historyCost = 0;
        (model, effort) = (currentModel, currentEffort);
        before = quota is not null && quota.Time <= time && quota.Time >= time.AddMinutes(-15) ? quota : null;
        five = week = null;
    }

    public void SetContext(string? turnId, string nextModel, string nextEffort)
    {
        if (id is not null && (turnId is null || id == turnId))
        {
            model = calls == 0 || model == nextModel ? nextModel : "";
            effort = calls == 0 || effort == nextEffort ? nextEffort : "";
        }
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
                {
                    double excess = usage.Input - freshInput;
                    historyCost += CreditRates.At(model, start)?.Estimate(excess, excess * cachedInput / usage.Input, 0) ?? 0;
                }
                output += usage.Output;
            }
        }
        if (id is null) return;
        if (sample.Time > progress) progress = sample.Time;
        if (sample.Five is not null) five = new(sample.Time, sample.Five);
        if (sample.Week is not null) week = new(sample.Time, sample.Week);
    }

    public bool End(string turnId, DateTimeOffset time, RequestStatus status)
    {
        if (id != turnId) return false;
        var request = Summary(time, status);
        finished.Enqueue(request);
        if (status == RequestStatus.Completed) onCompleted?.Invoke(turnId, request);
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
        new(start, time < start ? start : time, model, effort, calls, input, cached, output, five, week, status,
            freshInput > 0 && model.Length > 0 && model == freshModel && CreditRates.At(model, start) is not null
                ? historyCost : null)
        {
            FiveBefore = before?.Five is { } previousFive ? new(before.Time, previousFive) : null,
            WeekBefore = before?.Week is { } previousWeek ? new(before.Time, previousWeek) : null
        };
}
