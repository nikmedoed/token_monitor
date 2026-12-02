using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TokenMonitor;

sealed record CreditRate(string Model, DateOnly From, double Input, double Cached, double Output)
{
    public double Estimate(double input, double cached, double output) =>
        ((input - cached) * Input + cached * Cached + output * Output) / 1_000_000;
}

static class CreditRates
{
    private static readonly CreditRate[] BuiltIn =
    [
        new("gpt-6.2-astra", default, 200, 10, 1000),
        new("gpt-6.2-sol", default, 50, 2.5, 250),
        new("gpt-6-astra", default, 250, 25, 1250),
        new("gpt-6.1-sol", default, 50, 2.5, 250),
        new("gpt-6.1-terra", default, 25, 1.25, 125),
        new("gpt-6-sol", default, 50, 5, 250),
        new("gpt-6-luna", default, 2.5, .25, 12.5),
        new("gpt-5.6-sol", default, 100, 10, 500),
        new("gpt-5.6-terra", default, 50, 5, 300),
        new("gpt-5.6-luna", default, 5, .5, 30),
        new("gpt-5.5", default, 125, 12.5, 750),
        new("gpt-5.3-codex", default, 43.75, 4.375, 350),
        new("gpt-5.2", default, 43.75, 4.375, 350),
        new("demo", default, 50, 2.5, 250)
    ];

    private static readonly ILookup<string, CreditRate> Rates = BuiltIn.Concat(ReadOverrides())
        .Reverse().OrderByDescending(rate => rate.From).ToLookup(rate => rate.Model, StringComparer.OrdinalIgnoreCase);

    public static CreditRate? At(string model, DateTimeOffset time) =>
        Rates[model].FirstOrDefault(rate => rate.From <= DateOnly.FromDateTime(time.UtcDateTime));

    private static CreditRate[] ReadOverrides()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Codex Live Monitor", "credit-rates.json");
        try
        {
            return (JsonSerializer.Deserialize<CreditRate[]>(File.ReadAllText(path), JsonSerializerOptions.Web) ?? [])
                .Where(rate => rate is not null && !string.IsNullOrWhiteSpace(rate.Model) &&
                    Valid(rate.Input) && Valid(rate.Cached) && Valid(rate.Output)).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }

        static bool Valid(double value) => double.IsFinite(value) && value >= 0;
    }
}
