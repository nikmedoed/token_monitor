using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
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
using System.Windows.Shapes;
using Path = System.IO.Path;
using ShapePath = System.Windows.Shapes.Path;
using static TokenMonitor.MonitorVisuals;
using static TokenMonitor.UiText;

namespace TokenMonitor;

sealed class DetailsWindow : Window
{
    private static readonly string PositionFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Codex Live Monitor", "details-position.txt");
    private static readonly string TopmostFile = Path.Combine(
        Path.GetDirectoryName(PositionFile)!, "details-topmost.txt");
    private static bool? savedTopmost;
    private const uint MoveWithoutResizingOrActivating = 0x0015;
    private const int EnterSizeMove = 0x0231;
    private const int ExitSizeMove = 0x0232;
    private const double DetailsWidth = 472;
    private const double StatisticsWidth = 472;
    private const double DefaultRightMargin = 20;
    private const double DefaultBottomMargin = 16;

    private ScrollViewer? detailsScroll;
    private ScrollViewer? statisticsScroll;
    private ContextMenu? languageMenu;
    private bool showStatistics;
    private bool useDefaultPosition;
    private Point? moveOrigin;
    private readonly bool preview;
    private double expandedWidth = DetailsWidth + StatisticsWidth;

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
        if (!preview) RememberPosition();
    }

    private static bool ReadTopmost()
    {
        try
        {
            return !bool.TryParse(File.ReadAllText(TopmostFile), out bool topmost) || topmost;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return true;
        }
    }

    private void SaveTopmost()
    {
        savedTopmost = Topmost;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TopmostFile)!);
            File.WriteAllText(TopmostFile, Topmost.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { }
    }

    private void RememberPosition()
    {
        var position = ReadPosition();
        useDefaultPosition = position is null;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source)
                source.AddHook(SavePositionAfterMove);
        };
        Loaded += (_, _) =>
        {
            if (position is not { } saved)
            {
                AnchorToWorkArea();
                return;
            }
            var area = System.Windows.Forms.Screen.FromPoint(saved).WorkingArea;
            var origin = PointToScreen(new Point());
            var scale = VisualTreeHelper.GetDpi(this);
            int visibleWidth = (int)Math.Ceiling(72 * scale.DpiScaleX);
            int captionHeight = (int)Math.Ceiling(36 * scale.DpiScaleY);
            int x = Math.Clamp(saved.X, area.Left, Math.Max(area.Left, area.Right - visibleWidth));
            int y = Math.Clamp(saved.Y, area.Top, Math.Max(area.Top, area.Bottom - captionHeight));
            if (origin.X != x || origin.Y != y)
                SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, x, y, 0, 0,
                    MoveWithoutResizingOrActivating);
        };
        SizeChanged += (_, _) => AnchorToWorkArea();
    }

    private void AnchorToWorkArea()
    {
        if (!useDefaultPosition || !IsLoaded || moveOrigin is not null || WindowState != WindowState.Normal) return;

        var handle = new WindowInteropHelper(this).Handle;
        var area = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ??
            System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var scale = VisualTreeHelper.GetDpi(this);
        int x = Math.Max(area.Left, area.Right - (int)Math.Round((ActualWidth + DefaultRightMargin) * scale.DpiScaleX));
        int y = Math.Max(area.Top, area.Bottom - (int)Math.Round((ActualHeight + DefaultBottomMargin) * scale.DpiScaleY));
        var origin = PointToScreen(new Point());
        if (origin.X != x || origin.Y != y)
            SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, MoveWithoutResizingOrActivating);
    }

    private IntPtr SavePositionAfterMove(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!IsLoaded || WindowState != WindowState.Normal)
            return IntPtr.Zero;
        if (message == EnterSizeMove) moveOrigin = PointToScreen(new Point());
        if (message != ExitSizeMove) return IntPtr.Zero;

        var origin = PointToScreen(new Point());
        var previous = moveOrigin;
        moveOrigin = null;
        if (origin == previous)
        {
            AnchorToWorkArea();
            return IntPtr.Zero;
        }
        useDefaultPosition = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PositionFile)!);
            File.WriteAllText(PositionFile, FormattableString.Invariant($"{Math.Round(origin.X)},{Math.Round(origin.Y)}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { }
        return IntPtr.Zero;
    }

    private static System.Drawing.Point? ReadPosition()
    {
        try
        {
            var parts = File.ReadAllText(PositionFile).Split(',');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) &&
                int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
                return new System.Drawing.Point(x, y);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { }
        return null;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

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
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(DetailsWidth - 2) });
        var statisticsColumn = new ColumnDefinition
        {
            Width = new GridLength(!demo && showStatistics ? expandedWidth - DetailsWidth : 0)
        };
        columns.ColumnDefinitions.Add(statisticsColumn);
        double maxBodyHeight = Math.Max(100, SystemParameters.WorkArea.Height - 62);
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
                Content = statisticsBody, MaxHeight = maxBodyHeight,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            statisticsScroll = rightScroll;
            var rightColumn = new Border
            {
                BorderBrush = ColorOf("#354659"), BorderThickness = new Thickness(1, 0, 0, 0),
                Child = rightScroll, Visibility = showStatistics ? Visibility.Visible : Visibility.Collapsed
            };
            // Canvas keeps the statistics content out of the window's automatic height calculation.
            var rightColumnHost = new Canvas();
            rightColumn.SetBinding(WidthProperty, new Binding(nameof(ActualWidth)) { Source = rightColumnHost });
            rightColumn.SetBinding(HeightProperty, new Binding(nameof(ActualHeight)) { Source = rightColumnHost });
            rightColumnHost.Children.Add(rightColumn);
            Grid.SetColumn(rightColumnHost, 1);
            columns.Children.Add(rightColumnHost);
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
                rightColumn.Visibility = showStatistics ? Visibility.Visible : Visibility.Collapsed;
                if (showStatistics) ExpandForStatistics();
                statisticsColumn.Width = new GridLength(showStatistics ? expandedWidth - DetailsWidth : 0);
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
        columns.Children.Add(detailsScroll);
        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(columns);
        Content = new Border
        {
            Background = BackgroundColor, BorderBrush = ColorOf("#354659"), BorderThickness = new Thickness(1), Child = layout
        };
        if (offset > 0) detailsScroll.ScrollToVerticalOffset(offset);

        void AddMetric(string label, string value)
        {
            metrics.Children.Add(Metric(label, value));
            statistics.Add($"{label} · {value}");
        }

    }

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

    private void ExpandForStatistics()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var area = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var origin = PointToScreen(new Point());
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        expandedWidth = Math.Min(DetailsWidth + StatisticsWidth,
            Math.Max(DetailsWidth + 160, area.Width / scale));
        if (useDefaultPosition) return;
        int width = (int)Math.Ceiling(expandedWidth * scale);
        int x = Math.Clamp((int)Math.Round(origin.X), area.Left, Math.Max(area.Left, area.Right - width));
        if (x != (int)Math.Round(origin.X))
            SetWindowPos(handle, IntPtr.Zero, x, (int)Math.Round(origin.Y), 0, 0, MoveWithoutResizingOrActivating);
    }

    private DockPanel BuildHeader(Button journal, Button copy, bool demo, Func<Task> switchSource)
    {
        var header = new DockPanel
        {
            Height = 36, LastChildFill = true, Background = PanelColor
        };
        AddCaptionButton("×", T("Close"), () => SystemCommands.CloseWindow(this));

        var pin = Action("");
        pin.Width = 32;
        pin.Height = 30;
        pin.Margin = new Thickness(0);
        var pinIcon = new ShapePath
        {
            Data = Geometry.Parse("M9,2 H15 L14,8 L17,11 V13 H7 V11 L10,8 Z M12,13 V19"),
            Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round, StrokeEndLineCap = PenLineCap.Round
        };
        pin.Content = pinIcon;
        void UpdatePin()
        {
            pinIcon.Stroke = Topmost ? Mint : MutedColor;
            pinIcon.Fill = Topmost ? Mint : Brushes.Transparent;
            pin.ToolTip = Topmost ? T("Unpin") : T("Pin");
            System.Windows.Automation.AutomationProperties.SetName(pin, (string)pin.ToolTip);
        }
        pin.Click += (_, _) =>
        {
            Topmost = !Topmost;
            if (!preview) SaveTopmost();
            UpdatePin();
        };
        UpdatePin();
        AddControl(pin);
        AddControl(BuildLanguageButton());
        AddCaptionButton("−", T("Minimize"), () => SystemCommands.MinimizeWindow(this));

        if (demo)
        {
            var mode = Action(T("Demo"), async () => await switchSource());
            mode.ToolTip = T("DisableDemo");
            AddControl(mode);
        }
        AddControl(copy);
        var title = Label("Codex Live Monitor", 15, ForegroundColor, bold: true);
        title.Margin = new Thickness(10, 0, 0, 0);
        title.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(title, Dock.Left);
        header.Children.Add(title);
        WindowChrome.SetIsHitTestVisibleInChrome(journal, true);
        header.Children.Add(journal);
        return header;

        void AddCaptionButton(string glyph, string name, Action click)
        {
            var button = Action(glyph, click);
            button.Foreground = ForegroundColor;
            button.FontSize = 18;
            button.Width = 36;
            button.Margin = new Thickness(0);
            button.ToolTip = name;
            System.Windows.Automation.AutomationProperties.SetName(button, name);
            AddControl(button);
        }

        void AddControl(Button button)
        {
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            DockPanel.SetDock(button, Dock.Right);
            header.Children.Add(button);
        }
    }

    private Button BuildLanguageButton()
    {
        var button = Action(FormattingCulture.TwoLetterISOLanguageName.ToUpperInvariant());
        button.Width = 34;
        button.Height = 30;
        button.Margin = new Thickness(0);
        button.ToolTip = T("Language");
        System.Windows.Automation.AutomationProperties.SetName(button, T("Language"));
        button.Click += (_, _) =>
        {
            var menu = new ContextMenu
            {
                PlacementTarget = button,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
            };
            AddChoice(T("SystemLanguage"), UiLanguage.System);
            AddChoice("English", UiLanguage.English);
            AddChoice("Русский", UiLanguage.Russian);
            languageMenu = menu;
            menu.Closed += (_, _) =>
            {
                languageMenu = null;
                Dispatcher.BeginInvoke(() => LanguageMenuClosed?.Invoke());
            };
            menu.IsOpen = true;

            void AddChoice(string label, UiLanguage language)
            {
                var item = new MenuItem
                {
                    Header = label,
                    IsCheckable = true,
                    IsChecked = LanguageChoice == language
                };
                item.Click += (_, _) => LanguageSelected?.Invoke(language);
                menu.Items.Add(item);
            }
        };
        return button;
    }

    private static CheckBox StartupOption(Window details)
    {
        var option = new CheckBox
        {
            Content = T("StartWithWindows"),
            Foreground = MutedColor,
            Margin = new Thickness(0, 6, 0, 0)
        };
        try { option.IsChecked = WindowsStartup.IsEnabled(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            option.IsEnabled = false;
            option.ToolTip = T("StartupUnavailable");
        }

        option.Click += (_, _) =>
        {
            bool enabled = option.IsChecked == true;
            try { WindowsStartup.SetEnabled(enabled); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                option.IsChecked = !enabled;
                MessageBox.Show(details, T("StartupFailed"),
                    "Codex Live Monitor", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        return option;
    }

    private static Button Action(string title, Action? click = null)
    {
        var button = new Button
        {
            Content = title, Foreground = Mint, Background = PanelColor, BorderThickness = new Thickness(0),
            Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(0, 0, 8, 0),
            FontSize = 11, Cursor = Cursors.Hand
        };
        if (click is not null) button.Click += (_, _) => click();
        return button;
    }

    private static StackPanel Metric(string label, string value)
    {
        var content = new StackPanel();
        content.Children.Add(Label(label, 11, MutedColor));
        content.Children.Add(Label(value, 16, ForegroundColor, bold: true));
        return content;
    }

    private static Viewbox? Graph(long[] points)
    {
        if (points.Length < 2) return null;

        const double width = 450, height = 68;
        var canvas = new Canvas { Width = width, Height = height, Background = PanelColor };
        double max = Math.Max(1, points.Max());
        foreach (double y in new[] { height / 4, height / 2, height * 3 / 4 })
            canvas.Children.Add(new Line { X1 = 8, X2 = width - 8, Y1 = y, Y2 = y, Stroke = ColorOf("#2A394B") });
        var line = new Polyline { Stroke = Mint, StrokeThickness = 2 };
        for (int i = 0; i < points.Length; i++)
            line.Points.Add(new Point(8 + i * (width - 16) / (points.Length - 1), height - 4 - points[i] / max * (height - 8)));
        canvas.Children.Add(line);
        return new Viewbox { Height = height, Stretch = Stretch.Fill, Margin = new Thickness(0, 2, 0, 0), Child = canvas };
    }

    private static Border QuotaCard(string title, Limit? limit, DateTimeOffset now, double? requestsLeft,
        TimeSpan window, Thickness margin, List<string> statistics)
    {
        double? remaining = RemainingPercent(limit, now);
        Brush accent = remaining switch
        {
            null => MutedColor,
            <= 15 => Amber,
            _ => Mint
        };
        string resetText = T("NoReset");
        double? timeRemaining = null;
        if (limit is not null)
        {
            var reset = DateTimeOffset.FromUnixTimeSeconds(limit.Resets).ToOffset(now.Offset);
            var untilReset = reset - now;
            resetText = T("QuotaReset", Countdown(untilReset), reset);
            if (untilReset > TimeSpan.Zero)
                timeRemaining = Math.Clamp(untilReset / window, 0, 1);
            else
                resetText += " · " + T("WaitingForQuota");
        }

        var panel = new StackPanel();
        var heading = new DockPanel();
        var percentLabel = Label(remaining is { } percent ? percent.ToString("0.#", FormattingCulture) + "%" : "—",
            16, accent, bold: true);
        DockPanel.SetDock(percentLabel, Dock.Right);
        heading.Children.Add(percentLabel);
        var titleLabel = Label(title, 12, ForegroundColor, bold: true);
        titleLabel.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(titleLabel);
        panel.Children.Add(heading);
        statistics.Add($"{title} · {percentLabel.Text} · {resetText}");
        var bar = new Grid { Height = 3, Background = BackgroundColor, Margin = new Thickness(0, 3, 0, 0) };
        double fill = remaining ?? 0;
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fill, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - fill, GridUnitType.Star) });
        bar.Children.Add(new Border { Background = Mint, CornerRadius = new CornerRadius(2) });
        panel.Children.Add(bar);
        if (timeRemaining is { } fraction)
            panel.Children.Add(ResetMarker(fraction));
        var resetLabel = Label(resetText, 11, MutedColor, top: timeRemaining is null ? 3 : 0);
        resetLabel.TextAlignment = TextAlignment.Center;
        resetLabel.TextWrapping = TextWrapping.NoWrap;
        resetLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        resetLabel.ToolTip = resetText;
        panel.Children.Add(resetLabel);
        var forecast = Label(requestsLeft is { } count ? T("EstimatedRequests", count) : T("QuotaForecastUnavailable"),
            11, requestsLeft is null ? MutedColor : accent);
        forecast.ToolTip = T("QuotaEstimateTooltip");
        forecast.TextAlignment = TextAlignment.Left;
        panel.Children.Add(forecast);
        statistics.Add(forecast.Text);
        return new Border
        {
            Background = PanelColor, CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 4, 8, 5), Margin = margin, Child = panel
        };
    }

    private static string Countdown(TimeSpan remaining)
    {
        var rounded = TimeSpan.FromMinutes(Math.Ceiling(Math.Max(0, remaining.TotalMinutes)));
        if (rounded.Days > 0) return T("ResetDays", rounded.Days, rounded.Hours, rounded.Minutes);
        if (rounded.Hours > 0) return T("ResetHours", rounded.Hours, rounded.Minutes);
        return rounded.Minutes > 0 ? T("ResetMinutes", rounded.Minutes) : T("ResetDue");
    }

    private static Canvas ResetMarker(double fraction)
    {
        var canvas = new Canvas { Height = 6 };
        var pointer = new Polyline
        {
            Points = new PointCollection { new Point(0, 4), new Point(3, 0), new Point(6, 4), new Point(3, 4) },
            Stroke = ForegroundColor, Fill = ForegroundColor, StrokeThickness = 1
        };
        Canvas.SetTop(pointer, 1);
        canvas.Children.Add(pointer);
        canvas.SizeChanged += (_, args) =>
        {
            if (!args.WidthChanged) return;
            double width = canvas.ActualWidth;
            double x = width * fraction;
            Canvas.SetLeft(pointer, Math.Clamp(x - 3, 0, Math.Max(0, width - 7)));
        };
        return canvas;
    }
}
