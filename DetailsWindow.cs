using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using ShapePath = System.Windows.Shapes.Path;
using static TokenMonitor.MonitorVisuals;
using static TokenMonitor.UiText;

namespace TokenMonitor;

sealed partial class DetailsWindow : Window
{
    private const double DetailsWidth = 472;
    private const double StatisticsWidth = 472;
    private const int DwmBorderColor = 34;
    private static readonly SolidColorBrush OutlineColor = (SolidColorBrush)ColorOf("#354659");

    private ScrollViewer? detailsScroll;
    private ScrollViewer? statisticsScroll;
    private ContextMenu? languageMenu;
    private bool showStatistics;
    private Action? updateStatisticsLayout;
    private readonly bool preview;
    private bool nativeOutline;

    public bool IsLanguageMenuOpen => languageMenu?.IsOpen == true;
    public event Action? LanguageMenuClosed;
    public event Action<UiLanguage>? LanguageSelected;

    public DetailsWindow(bool preview)
    {
        this.preview = preview;
        Icon = BitmapFrame.Create(IconUri);
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 36,
            ResizeBorderThickness = new Thickness(0),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = !preview;
        ShowActivated = !preview;
        Topmost = preview || (savedTopmost ??= ReadTopmost());
        Background = BackgroundColor;
        Foreground = ForegroundColor;
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        if (!preview && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            SourceInitialized += (_, _) =>
            {
                var color = OutlineColor.Color;
                int colorRef = color.R | (color.G << 8) | (color.B << 16);
                nativeOutline = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle,
                    DwmBorderColor, in colorRef, sizeof(int)) == 0;
                if (nativeOutline && Content is Border border) border.BorderBrush = Brushes.Transparent;
            };
        if (!preview) RememberPosition();
    }

    public void Render(Snapshot? snapshot, DateTimeOffset now, bool error, bool demo,
        string? selectedJournal, GlobalUsage? global, Func<Task> switchSource, Func<Button, Task> openJournalMenu)
    {
        Title = T("DetailsTitle");
        var latest = snapshot?.Latest;
        var last = latest?.Last;
        var quota = snapshot?.Quota;
        var five = quota?.Five;
        var week = quota?.Week;
        var (context, share, contextFill) = ContextUsage(snapshot);
        string alert = AlertText(snapshot?.Alert(now));
        var body = new StackPanel { Margin = new Thickness(10, 7, 10, 8) };
        var journalLink = new TextBlock
        {
            Text = demo ? T("DemoJournal") : selectedJournal is { } path
                ? T("SelectedJournal", JournalEntry.ShortId(path)) : T("LatestJournal"),
            TextDecorations = TextDecorations.Underline,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var journalButton = Action("");
        journalButton.Content = journalLink;
        journalButton.HorizontalAlignment = HorizontalAlignment.Center;
        journalButton.VerticalAlignment = VerticalAlignment.Center;
        journalButton.Margin = new Thickness(2, 0, 2, 0);
        journalButton.Background = Brushes.Transparent;
        journalButton.Padding = new Thickness(0, 2, 0, 2);
        journalButton.ToolTip = selectedJournal ?? journalLink.Text;
        journalButton.Click += async (_, _) => await openJournalMenu(journalButton);
        var statistics = new List<string> { Title, journalLink.Text };
        var copy = Action("", () =>
        {
            try { Clipboard.SetText(string.Join(Environment.NewLine, statistics)); }
            catch (ExternalException)
            {
                MessageBox.Show(this, T("CopyFailed"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        });
        copy.Content = new ShapePath
        {
            Data = Geometry.Parse("M7,6 H15 V16 H7 Z M4,13 H3 V2 H12 V4"),
            Width = 15, Height = 15, Stretch = Stretch.Uniform,
            Stroke = Mint, StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round
        };
        copy.Width = 30;
        copy.Height = 30;
        copy.Margin = new Thickness(0);
        copy.Padding = new Thickness(0);
        copy.ToolTip = T("CopyStatistics");
        System.Windows.Automation.AutomationProperties.SetName(copy, (string)copy.ToolTip);
        var header = BuildHeader(journalButton, copy, demo, switchSource);
        var overview = new StackPanel();
        var overviewLine = new DockPanel();
        var contextLabel = Label(T("Context"), 11, MutedColor);
        contextLabel.VerticalAlignment = VerticalAlignment.Center;
        contextLabel.Margin = new Thickness(0, 0, 7, 0);
        overviewLine.Children.Add(contextLabel);
        string contextValue = share.Length > 0 ? $"{context} · {share}" : context;
        var contextText = Label(contextValue, 18, contextFill >= .8 ? Amber : Mint, bold: true);
        contextText.Margin = new Thickness(0, 0, 10, 0);
        overviewLine.Children.Add(contextText);

        string model = demo && snapshot is not null ? T("DemoModel") : snapshot?.Model is { Length: > 0 } value ? value : T("UnknownModel");
        string effort = snapshot?.Effort is { Length: > 0 } level ? " · " + level : "";
        string time = latest is null ? "" : $"{latest.Time.ToOffset(now.Offset):HH:mm:ss} · ";
        string engine = snapshot is null ? "" : " · " + T("CodexVersion",
            snapshot.Version.Length > 0 ? snapshot.Version : T("GlobalUnknownVersion"));
        var modelText = Label(time + model + effort + engine, 11, MutedColor);
        modelText.TextAlignment = TextAlignment.Right;
        modelText.VerticalAlignment = VerticalAlignment.Center;
        overviewLine.Children.Add(modelText);
        overview.Children.Add(overviewLine);
        statistics.Add($"{T("Context")} · {contextValue}");
        statistics.Add(modelText.Text);

        var metrics = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 4, 0, 0) };
        AddMetric(T("SessionInput"), latest?.Total is { } total ? Short(total.Input) : "—");
        AddMetric(T("UsageSteps"), snapshot?.CallCount.ToString(FormattingCulture) ?? "—");
        AddMetric(T("SessionCache"),
            latest?.Total is { Input: > 0 } usage ? (usage.Cached / (double)usage.Input).ToString("P1", FormattingCulture) : "—");
        overview.Children.Add(metrics);
        body.Children.Add(new Border
        {
            Background = PanelColor, CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 5, 8, 5), Child = overview
        });

        string status = error ? T("JournalUnavailable") : (snapshot is null ? selectedJournal is null
            ? T("WaitingForJournal") : T("EmptyJournal") : alert);
        if (status.Length > 0)
        {
            body.Children.Add(Label(status, 11, alert.Length > 0 || error ? Amber : MutedColor, top: 4));
            statistics.Add(status);
        }

        string lastStep = last is null ? T("LastStepUnavailable") :
            T("LastStepDetails", Short(Math.Max(0, last.Input - last.Cached)), Short(last.Cached),
                Short(last.Output), Short(last.Reasoning));
        body.Children.Add(Label(lastStep, 11, MutedColor, top: 3));
        statistics.Add(lastStep);

        body.Children.Add(Label(T("InputPerStep"), 11, ForegroundColor, bold: true, top: 4));
        var points = snapshot?.Calls.TakeLast(45).Select(p => p.Last!.Input).ToArray() ?? [];
        if (Graph(points) is { } graph)
        {
            body.Children.Add(graph);
            statistics.Add(T("InputPerStep") + " · " + string.Join(" · ", points));
        }
        else
        {
            string graphStatus = points.Length == 1 ? T("GraphSingleStep", Short(points[0])) : T("InsufficientData");
            body.Children.Add(Label(graphStatus, 11, MutedColor));
            statistics.Add(T("InputPerStep") + " · " + graphStatus);
        }

        body.Children.Add(Label(T("RemainingQuotas"), 12, ForegroundColor, bold: true, top: 7));
        var quotas = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 3, 0, 0) };
        statistics.Add("");
        statistics.Add(T("RemainingQuotas"));
        quotas.Children.Add(QuotaCard(T("FiveHours"), five, now, RemainingRequests(five, weekly: false),
            TimeSpan.FromHours(5), new Thickness(0, 0, 4, 0), statistics));
        quotas.Children.Add(QuotaCard(T("SevenDays"), week, now, RemainingRequests(week, weekly: true),
            TimeSpan.FromDays(7), new Thickness(4, 0, 0, 0), statistics));
        body.Children.Add(quotas);

        double? RemainingRequests(Limit? limit, bool weekly) => snapshot?.RemainingRequests(
            RemainingPercent(limit, now), limit, weekly);

        double? rate = snapshot?.Rate(now);
        string pace = rate is { } currentRate ? T("Pace", currentRate) : T("PaceUnavailable");
        var exhaustion = snapshot?.MinutesUntilLimit(now);
        if (exhaustion is { } minutes) pace += T("UntilLimit", Math.Ceiling(minutes));
        body.Children.Add(Label(pace, 11, exhaustion is null ? MutedColor : Amber, top: 2));
        statistics.Add(pace);
        body.Children.Add(new Border { Height = 1, Background = ColorOf("#354659"), Margin = new Thickness(0, 7, 0, 0) });
        statistics.Add("");
        int requestSectionStart = body.Children.Count;
        RequestDetails.AppendTo(body, snapshot?.Requests, snapshot?.AccountUsage, now);
        foreach (var row in body.Children.Cast<UIElement>().Skip(requestSectionStart))
        {
            if (row is TextBlock line) statistics.Add(line.Text);
            if (row is Grid tableRow)
                statistics.Add(string.Join("\t", tableRow.Children.OfType<TextBlock>().Select(cell => cell.Text)));
        }
        var footer = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var columns = new Grid();
        var leftColumn = new ColumnDefinition();
        var rightColumn = new ColumnDefinition();
        columns.ColumnDefinitions.Add(leftColumn);
        columns.ColumnDefinitions.Add(rightColumn);
        double maxBodyHeight = MaxBodyHeight();
        var mainColumn = new DockPanel();
        Canvas? statisticsHost = null;
        Border? statisticsBorder = null;
        if (!demo)
        {
            var globalLines = GlobalLines(global, demo, now.Offset).ToArray();
            statistics.Add("");
            statistics.AddRange(globalLines.Select(line => line.Text));

            var statisticsBody = new StackPanel { Margin = new Thickness(10, 7, 10, 8) };
            foreach (var (text, heading) in globalLines)
            {
                var line = Label(text, 12, heading ? ForegroundColor : MutedColor, heading,
                    top: heading && statisticsBody.Children.Count > 0 ? 7 : 1);
                line.TextWrapping = TextWrapping.Wrap;
                statisticsBody.Children.Add(line);
            }
            double statisticsOffset = statisticsScroll?.VerticalOffset ?? 0;
            var rightScroll = new ScrollViewer
            {
                Content = statisticsBody,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            statisticsScroll = rightScroll;
            statisticsBorder = new Border
            {
                BorderBrush = ColorOf("#354659"), BorderThickness = new Thickness(1, 0, 0, 0),
                Child = rightScroll, Visibility = showStatistics ? Visibility.Visible : Visibility.Collapsed
            };
            // Canvas keeps the statistics content out of the window's automatic height calculation.
            statisticsHost = new Canvas();
            statisticsBorder.SetBinding(WidthProperty, new Binding(nameof(ActualWidth)) { Source = statisticsHost });
            statisticsBorder.SetBinding(HeightProperty, new Binding(nameof(ActualHeight)) { Source = statisticsHost });
            statisticsHost.Children.Add(statisticsBorder);
            columns.Children.Add(statisticsHost);
            if (statisticsOffset > 0) rightScroll.ScrollToVerticalOffset(statisticsOffset);

            var globalButton = new ToggleButton
            {
                Content = T("GlobalStatistics"), IsChecked = showStatistics,
                Foreground = Mint, Background = PanelColor, BorderThickness = new Thickness(0),
                Padding = new Thickness(7, 4, 7, 4), FontSize = 11, Cursor = Cursors.Hand
            };
            globalButton.Click += (_, _) =>
            {
                showStatistics = globalButton.IsChecked == true;
                updateStatisticsLayout?.Invoke();
            };
            DockPanel.SetDock(globalButton, Dock.Right);
            footer.Children.Add(globalButton);
        }
        footer.Children.Add(StartupOption(this));
        body.Children.Add(footer);

        double offset = detailsScroll?.VerticalOffset ?? 0;
        detailsScroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = maxBodyHeight
        };
        DockPanel.SetDock(header, Dock.Top);
        mainColumn.Children.Add(header);
        mainColumn.Children.Add(detailsScroll);
        columns.Children.Add(mainColumn);
        updateStatisticsLayout = () =>
        {
            bool open = !demo && showStatistics;
            bool statisticsOnLeft = open && anchorRight;
            double mainWidth = DetailsWidth - 2;
            double panelWidth = StatisticsWidth;
            if (anchorScreen is { } screen)
            {
                var area = screen.WorkingArea;
                int available = anchorRight ? corner.X - area.Left : area.Right - corner.X;
                double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
                // If the space beside the main panel is tight, use the rest of this display.
                panelWidth = Math.Clamp(available / scale - DetailsWidth, 0, StatisticsWidth);
                panelWidth = Math.Max(panelWidth, Math.Clamp(area.Width / scale - DetailsWidth, 0, 160));
            }

            leftColumn.Width = new GridLength(statisticsOnLeft ? panelWidth : mainWidth);
            rightColumn.Width = new GridLength(statisticsOnLeft ? mainWidth : open ? panelWidth : 0);
            Grid.SetColumn(mainColumn, statisticsOnLeft ? 1 : 0);
            if (statisticsHost is not null && statisticsBorder is not null)
            {
                Grid.SetColumn(statisticsHost, statisticsOnLeft ? 0 : 1);
                statisticsBorder.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                statisticsBorder.BorderThickness = statisticsOnLeft
                    ? new Thickness(0, 0, 1, 0) : new Thickness(1, 0, 0, 0);
            }
        };
        updateStatisticsLayout();
        Content = new Border
        {
            Background = BackgroundColor, BorderBrush = nativeOutline ? Brushes.Transparent : OutlineColor,
            BorderThickness = new Thickness(1), Child = columns
        };
        if (offset > 0) detailsScroll.ScrollToVerticalOffset(offset);

        void AddMetric(string label, string value)
        {
            metrics.Children.Add(Metric(label, value));
            statistics.Add($"{label} · {value}");
        }

    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, in int value, int size);

    private static IEnumerable<(string Text, bool Heading)> GlobalLines(GlobalUsage? global, bool demo, TimeSpan offset)
    {
        yield return (T("GlobalStatistics"), true);
        if (global is null || global.Versions.Length == 0)
        {
            yield return (T(global is null && !demo ? "GlobalLoading" : "GlobalEmpty"), false);
            yield break;
        }
        if (global.Concentration is { } concentration)
        {
            yield return (T("GlobalConcentration"), true);
            yield return (T("GlobalCreditShare", Percent(concentration.CreditShare), concentration.PricedCount, concentration.Count), false);
            yield return (T("GlobalDurationShare", Percent(concentration.DurationShare)), false);
            yield return (T("GlobalCallThresholds", Percent(concentration.OverTenCalls), Percent(concentration.OverTwentyCalls)), false);
            yield return (T("GlobalDurationThresholds", Percent(concentration.OverThreeMinutes), Percent(concentration.OverFiveMinutes)), false);
        }
        foreach (var version in global.Versions.GroupBy(row => row.Version))
        {
            yield return (T("CodexVersion", version.Key.Length > 0 ? version.Key : T("GlobalUnknownVersion")), true);
            yield return (T("GlobalPeriod", version.Min(row => row.First).ToOffset(offset),
                version.Max(row => row.Last).ToOffset(offset)), false);
            bool multipleGroups = version.Skip(1).Any();
            foreach (var group in version)
            {
                yield return (T("GlobalVersion", group.Model.Length > 0 ? group.Model : T("UnknownModel"),
                    group.Effort.Length > 0 ? group.Effort : T("GlobalUnknownEffort"), group.Count), true);
                if (multipleGroups)
                    yield return (T("GlobalPeriod", group.First.ToOffset(offset), group.Last.ToOffset(offset)), false);
                yield return (T("GlobalRequest", Pair(group.Calls), Pair(group.Seconds), Pair(group.Cost)), false);
                yield return (Quota(T("FiveHours"), group.Five), false);
                yield return (Quota(T("SevenDays"), group.Week), false);
            }
        }

        static string Percent(double? share) => share?.ToString("P1", FormattingCulture) ?? "—";

        static string Pair(Percentiles? metrics) => metrics is null ? "—" :
            T("PercentilePair", metrics.Median, metrics.P90);

        static string Quota(string title, GlobalQuotaStatistics? quota) =>
            quota?.Text(title) ?? T("GlobalNoQuota", title);
    }
}
