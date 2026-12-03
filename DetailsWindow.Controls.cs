using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Shapes;
using ShapePath = System.Windows.Shapes.Path;

using static TokenMonitor.MonitorVisuals;
using static TokenMonitor.UiText;

namespace TokenMonitor;

sealed partial class DetailsWindow
{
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
        var forecast = Label(requestsLeft is { } count ? T("EstimatedRequestsDetailed", count) : T("QuotaForecastUnavailable"),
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
