using System;
using System.Collections.Generic;

namespace TokenMonitor;

static class Demo
{
    private const string DemoModel = "demo";

    public static Snapshot Create(int frame, DateTimeOffset now)
    {
        long[] inputs = [34000, 38500, 43200, 51000, 60600, 71400, 86200, 114000, 152000, 198000, 237000, 258000];
        var samples = new List<Sample>();
        Usage total = new(0, 0, 0, 0, 0);
        for (int i = 0; i <= frame; i++)
        {
            long input = inputs[i];
            long cached = input - (i < 8 ? 1600 + i * 230 : 14000 + (i - 8) * 2800);
            var last = new Usage(input, cached, 1400, 900, input + 1400);
            total = new(total.Input + input, total.Cached + cached, total.Output + 1400,
                total.Reasoning + 900, total.Total + input + 1400);
            samples.Add(new(now.AddMinutes((i - frame) * 1.2), last, total, 320000,
                new(42 + i * 2, now.AddHours(2).ToUnixTimeSeconds()),
                new(29 + i * .4, now.AddDays(4).ToUnixTimeSeconds())));
        }
        var requests = new RequestTracker();
        Sample? previous = null;
        for (int i = 0; i < samples.Count; i++)
        {
            var point = samples[i];
            string id = (i / 2).ToString();
            if (i % 2 == 0) requests.Start(id, point.Time.AddSeconds(-10), previous, DemoModel);
            requests.Observe(point, true);
            if (i % 2 == 1) requests.End(id, point.Time.AddSeconds(5), RequestStatus.Completed);
            previous = point;
        }
        return new(DemoModel, "High", samples.ToArray(), samples.ToArray(), samples.Count, requests.History(), "0.171.0");
    }
}
