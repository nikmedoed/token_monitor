using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static TokenMonitor.UiText;

namespace TokenMonitor;

static class MonitorVisuals
{
    public static readonly Brush BackgroundColor = ColorOf("#131A24");
    public static readonly Brush PanelColor = ColorOf("#1C2634");
    public static readonly Brush ForegroundColor = ColorOf("#EDF3FA");
    public static readonly Brush MutedColor = ColorOf("#A6B6CB");
    public static readonly Brush Mint = ColorOf("#65E5C1");
    public static readonly Brush Amber = ColorOf("#FFCC76");

    public static readonly Uri IconUri = new("pack://application:,,,/TokenMonitor.ico");

    public static double? RemainingPercent(Limit? limit, DateTimeOffset now) =>
        limit is null || limit.Resets <= now.ToUnixTimeSeconds() ? null : Math.Clamp(100 - limit.Used, 0, 100);

    public static string Countdown(TimeSpan remaining)
    {
        var rounded = TimeSpan.FromMinutes(Math.Ceiling(Math.Max(0, remaining.TotalMinutes)));
        if (rounded.Days > 0) return T("ResetDays", rounded.Days, rounded.Hours, rounded.Minutes);
        if (rounded.Hours > 0) return T("ResetHours", rounded.Hours, rounded.Minutes);
        return rounded.Minutes > 0 ? T("ResetMinutes", rounded.Minutes) : T("ResetDue");
    }

    public static string Short(long number) => number >= 1_000_000 ? (number / 1e6).ToString("0.#", FormattingCulture) + "M" :
        number >= 1000 ? (number / 1e3).ToString("0.#", FormattingCulture) + "K" : number.ToString(FormattingCulture);
    public static Brush ColorOf(string value) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
    public static TextBlock Label(string text, double size, Brush brush, bool bold = false, double top = 0) =>
        new()
        {
            Text = text, FontSize = size, Foreground = brush, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = new Thickness(0, top, 0, 0), TextWrapping = TextWrapping.Wrap
        };

    public static (string Value, string Share, double? Fill) ContextUsage(Snapshot? snapshot)
    {
        var latest = snapshot?.Latest;
        var last = latest?.Last;
        string value = last is null ? "—" : Short(last.Input);
        double? fill = latest?.Window > 0 && last is not null ? last.Input / (double)latest.Window : null;
        return (value, fill?.ToString("P0", FormattingCulture) ?? "", fill);
    }
}
