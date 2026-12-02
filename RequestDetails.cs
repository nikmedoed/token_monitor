using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static TokenMonitor.MonitorVisuals;
using static TokenMonitor.UiText;

namespace TokenMonitor;

static class RequestDetails
{
    public static void AppendTo(StackPanel body, RequestHistory? history, AccountUsage? account, DateTimeOffset now)
    {
        var heading = Label(T("SessionRequests"), 12, ForegroundColor, bold: true, top: 5);
        body.Children.Add(heading);
        body.Children.Add(Label(T("RequestCostTooltip"), 11, MutedColor));
        string meanFive = Mean(5);
        string meanTwenty = Mean(20);
        body.Children.Add(Label(T("RequestMeans", meanFive, meanTwenty), 11, Mint, top: 2));
        string share = history?.HistoryShare()?.ToString("P0", FormattingCulture) ?? "—";
        var historyShare = Label(T("ContextOverhead", share), 11, MutedColor);
        historyShare.ToolTip = T("ContextOverheadTooltip");
        body.Children.Add(historyShare);

        if (history?.Active is { } active)
        {
            string current = T("ActiveRequest", active.Calls, CostText(active.Cost), Duration(active));
            string quota = T("QuotaDelta", Points(active.Five), Points(active.Week));
            body.Children.Add(Label(current + " · " + quota, 11, Mint, top: 2));
        }

        body.Children.Add(Label(T("NextRequestForecast"), 11, ForegroundColor, bold: true, top: 4));
        if (history?.Forecast() is { } forecast)
        {
            double difference = forecast.Current - forecast.Fresh;
            string outcome = difference >= 0 ? T("Savings") : T("ExtraCost");
            string percent = forecast.Current > 0 ? $" ({(Math.Abs(difference) / forecast.Current).ToString("P0", FormattingCulture)})" : "";
            var forecastLabel = Label(T("NewChat", CostText(forecast.Current), CostText(forecast.Fresh), outcome, CostText(Math.Abs(difference)), percent),
                11, difference >= 0 ? Mint : Amber, top: 3);
            forecastLabel.ToolTip = T("NewChatTooltip");
            body.Children.Add(forecastLabel);

            double savings = forecast.Current - forecast.Warm;
            string payback = savings <= 0 ? T("NoSavings") :
                T("PaybackRequest", Math.Floor((forecast.Fresh - forecast.Warm) / savings) + 1);
            var paybackLabel = Label(T("Payback", payback), 11, MutedColor, top: 2);
            paybackLabel.ToolTip = T("PaybackTooltip");
            body.Children.Add(paybackLabel);
        }
        else
        {
            body.Children.Add(Label(T("RequestForecastUnavailable"), 11, MutedColor));
            body.Children.Add(Label(T("Payback", "—"), 11, MutedColor));
        }

        if (history is { Finished.Length: > 0 })
        {
            body.Children.Add(Label(T("LastTenRequests"), 11, ForegroundColor, bold: true, top: 5));
            body.Children.Add(RequestRow([T("RequestStart"), T("RequestCalls"), T("RequestTime"), T("RequestCost"), T("RequestQuotaDelta")], MutedColor));
            foreach (var item in history.Finished.Reverse())
            {
                string start = item.Start.ToOffset(now.Offset).ToString("HH:mm");
                var row = RequestRow([start + (item.Status != RequestStatus.Completed ? " *" : ""), item.Calls.ToString(FormattingCulture),
                    Duration(item), item.Calls > 0 ? CostText(item.Cost) : "—", $"{Points(item.Five)} / {Points(item.Week)}"], ForegroundColor);
                row.ToolTip = item.Status switch
                {
                    RequestStatus.Aborted => T("RequestAborted"),
                    RequestStatus.MissingEnd => T("RequestMissingEnd"),
                    _ => null
                };
                body.Children.Add(row);
            }
        }
        else
        {
            body.Children.Add(Label(T("LastTenRequests"), 11, ForegroundColor, bold: true, top: 4));
            body.Children.Add(Label(T(history?.Active is null ? "NoRequestBoundaries" : "NoFinishedRequests"), 11, MutedColor));
        }

        string Mean(int count) => CostText(AccountUsage.MeanCost(account?.Recent ?? history?.RecentCompleted ?? [], count));
    }

    private static Grid RequestRow(string[] values, Brush brush)
    {
        var row = new Grid { Margin = new Thickness(0, 1, 0, 0) };
        int[] widths = [64, 59, 71, 83, 108];
        for (int i = 0; i < widths.Length; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths[i], GridUnitType.Star) });
            var cell = Label(values[i], 11.5, brush);
            Grid.SetColumn(cell, i);
            row.Children.Add(cell);
        }
        return row;
    }

    private static string CostText(double? value) => value?.ToString("0.###", FormattingCulture) ?? "—";
    private static string Points(double? value) => value?.ToString("0.##", FormattingCulture) ?? "—";
    private static string Duration(RequestSummary item)
    {
        var duration = item.End - item.Start;
        return duration.TotalHours >= 1 ? $"{(long)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}" :
            duration.TotalMinutes >= 1 ? duration.ToString(@"m\:ss") : T("Seconds", duration.TotalSeconds);
    }
}
