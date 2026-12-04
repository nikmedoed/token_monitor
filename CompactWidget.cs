using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Rectangle = System.Drawing.Rectangle;
using Forms = System.Windows.Forms;
using Point = System.Windows.Point;

using static TokenMonitor.MonitorVisuals;
using static TokenMonitor.UiText;

namespace TokenMonitor;

sealed class CompactWidget : Window
{
    private static readonly string PositionFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Codex Live Monitor", "widget-position.txt");

    private static readonly IntPtr TopmostWindow = new(-1);
    private const uint NoSizeOrActivation = 0x0011;
    private const uint PreviousWindow = 3;
    private const int ExtendedWindowStyle = -20;
    private const int ToolWindowStyle = 0x00000080;
    private const double OutlineRadius = 4;
    private static readonly Brush OutlineColor = ColorOf("#354659");
    private static readonly Brush FiveHourColor = ColorOf("#8EAFFF");
    private static readonly Brush SevenDayColor = ColorOf("#E2A6F7");

    private readonly TextBlock contextRow = Label("", 11, MutedColor);
    private readonly TextBlock fiveLabel = Label("", 11, FiveHourColor);
    private readonly TextBlock weekLabel = Label("", 11, SevenDayColor);
    private readonly QuotaOutline fiveOutline = new(FiveHourColor, rotated: false);
    private readonly QuotaOutline weekOutline = new(SevenDayColor, rotated: true);

    private readonly ToolTip quotaTooltip = new()
    {
        Placement = System.Windows.Controls.Primitives.PlacementMode.Top,
        IsHitTestVisible = false
    };
    private string fiveTooltip = "";
    private string weekTooltip = "";
    private FrameworkElement? hoveredQuota;

    private Point? press;
    private System.Drawing.Point? anchor;
    private (string Display, bool Right, bool Bottom, double Horizontal, double Vertical)? relativePosition;
    private bool migrateBottomLeft;
    private bool dragging;
    private bool legacyPosition;
    private bool pinned;

    public CompactWidget(bool preview, Action openDetails)
    {
        Title = "Codex Live Monitor";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        Cursor = Cursors.Hand;
        contextRow.ToolTip = T("WidgetTooltip");
        quotaTooltip.PlacementTarget = this;
        fiveLabel.Background = System.Windows.Media.Brushes.Transparent;
        weekLabel.Background = System.Windows.Media.Brushes.Transparent;
        BindQuotaHover(fiveLabel, weekly: false);
        BindQuotaHover(fiveOutline, weekly: false);
        BindQuotaHover(weekLabel, weekly: true);
        BindQuotaHover(weekOutline, weekly: true);
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) CloseQuotaTooltip();
        };

        var quotaRow = new StackPanel { Orientation = Orientation.Horizontal };
        quotaRow.Children.Add(fiveLabel);
        quotaRow.Children.Add(new Border
        {
            Width = 1, Height = 8, Margin = new Thickness(6, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center, Background = MutedColor
        });
        quotaRow.Children.Add(weekLabel);

        var rows = new StackPanel();
        rows.Children.Add(contextRow);
        rows.Children.Add(quotaRow);
        var layout = new Grid();
        layout.Children.Add(new Border
        {
            Background = BackgroundColor, BorderBrush = OutlineColor, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(OutlineRadius), Padding = new Thickness(5, 1, 5, 1), Child = rows
        });
        layout.Children.Add(fiveOutline);
        layout.Children.Add(weekOutline);
        Content = layout;

        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            var style = GetWindowLongW(handle, ExtendedWindowStyle);
            SetWindowLongW(handle, ExtendedWindowStyle, style | ToolWindowStyle);
        };

        if (!preview)
        {
            (anchor, legacyPosition) = ReadPosition();
            var placementTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            placementTimer.Tick += (_, _) => PlaceOnTaskbar();
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    pinned = false;
                    PlaceOnTaskbar();
                    placementTimer.Start();
                }
                else placementTimer.Stop();
            };
            Loaded += (_, _) => PlaceOnTaskbar();
            SizeChanged += (_, _) => PlaceOnTaskbar();
            Closed += (_, _) => placementTimer.Stop();
        }
        MouseLeftButtonDown += (_, e) =>
        {
            CloseQuotaTooltip();
            press = e.GetPosition(this);
            CaptureMouse();
        };
        MouseMove += (_, e) =>
        {
            if (press is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var offset = e.GetPosition(this) - start;
            if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            press = null;
            ReleaseMouseCapture();
            dragging = true;
            try { DragMove(); }
            finally { dragging = false; }
            if (!preview && GetWindowRect(new WindowInteropHelper(this).Handle, out var position))
            {
                SavePosition(Forms.Screen.FromRectangle(position.Bounds), position.Bounds);
            }
        };
        MouseLeftButtonUp += (_, _) =>
        {
            if (press is null) return;
            press = null;
            ReleaseMouseCapture();
            openDetails();
        };
        LostMouseCapture += (_, _) => press = null;
    }

    public void Render(Snapshot? snapshot, DateTimeOffset now, bool error)
    {
        var (context, share, fill) = ContextUsage(snapshot);
        var quota = snapshot?.Quota;
        string alert = error ? T("JournalUnavailable") : AlertText(snapshot?.Alert(now));
        contextRow.Text = T("ShortContext").TrimEnd() + " ";
        string value = share.Length > 0 ? $"{context} \u00B7 {share}" : context;
        contextRow.Inlines.Add(new Run(value) { Foreground = fill >= .8 ? Amber : ForegroundColor, FontWeight = FontWeights.SemiBold });
        if (alert.Length > 0)
            contextRow.Inlines.Add(new Run("  !") { Foreground = Amber, FontWeight = FontWeights.SemiBold });
        var five = quota?.Five;
        double? remaining = RemainingPercent(five, now);
        double? forecast = error ? null : snapshot?.RemainingRequests(remaining, five, weekly: false);
        fiveTooltip = UpdateQuota(fiveLabel, fiveOutline, T("ShortFiveHours"), T("FiveHours"), five, TimeSpan.FromHours(5));
        weekTooltip = UpdateQuota(weekLabel, weekOutline, T("ShortSevenDays"), T("SevenDays"), quota?.Week, TimeSpan.FromDays(7));

        if (hoveredQuota is not null)
            quotaTooltip.Content = hoveredQuota == weekLabel || hoveredQuota == weekOutline ? weekTooltip : fiveTooltip;

        string tooltip = alert.Length == 0 ? T("WidgetTooltip") : alert;
        contextRow.ToolTip = forecast is { } count
            ? tooltip + "\n" + T("EstimatedRequests", count) + "\n" + T("QuotaEstimateTooltip")
            : tooltip;

        string UpdateQuota(TextBlock label, QuotaOutline outline, string shortTitle, string title, Limit? limit, TimeSpan window)
        {
            double? percent = RemainingPercent(limit, now);
            label.Text = shortTitle.TrimEnd() + " ";
            label.Inlines.Add(new Run(percent is { } value ? value.ToString("0.#", FormattingCulture) + "%" : "\u2014")
            {
                Foreground = percent is null ? MutedColor : percent <= 15 ? Amber : Mint,
                FontWeight = FontWeights.SemiBold
            });

            string resetText = T("NoReset");
            double? timeRemaining = null;
            if (limit is not null)
            {
                var reset = DateTimeOffset.FromUnixTimeSeconds(limit.Resets).ToOffset(now.Offset);
                var untilReset = reset - now;
                resetText = T("QuotaReset", Countdown(untilReset), reset);
                if (untilReset <= TimeSpan.Zero)
                    resetText += " · " + T("WaitingForQuota");
                timeRemaining = Math.Clamp(untilReset / window, 0, 1);
            }

            outline.UpdateProgress((percent ?? 0) / 100, timeRemaining);
            return title + "\n" + resetText;
        }
    }

    private void BindQuotaHover(FrameworkElement target, bool weekly)
    {
        target.MouseEnter += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed || dragging) return;
            hoveredQuota = target;
            quotaTooltip.Content = weekly ? weekTooltip : fiveTooltip;
            quotaTooltip.IsOpen = true;
        };
        target.MouseLeave += (_, _) =>
        {
            if (hoveredQuota == target) CloseQuotaTooltip();
        };
    }

    private void CloseQuotaTooltip()
    {
        hoveredQuota = null;
        quotaTooltip.IsOpen = false;
    }

    private sealed class QuotaOutline(Brush color, bool rotated) : FrameworkElement
    {
        private static readonly Pen HoverArea = new(System.Windows.Media.Brushes.Transparent, 4);
        private StreamGeometry? path;
        private StreamGeometry? marker;
        private double remaining;
        private double? timeRemaining;

        public void UpdateProgress(double remaining, double? timeRemaining)
        {
            if (this.remaining == remaining && this.timeRemaining == timeRemaining) return;
            this.remaining = remaining;
            this.timeRemaining = timeRemaining;
            InvalidateVisual();
        }

        protected override HitTestResult? HitTestCore(PointHitTestParameters parameters) =>
            path?.StrokeContains(HoverArea, parameters.HitPoint) == true ||
            marker?.FillContains(parameters.HitPoint) == true
                ? new PointHitTestResult(this, parameters.HitPoint)
                : null;

        protected override void OnRender(DrawingContext drawing)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double stroke = Math.Round(dpi.DpiScaleX) / dpi.DpiScaleX;
            double inset = stroke / 2;
            double horizontal = ActualWidth - 2 * (inset + OutlineRadius);
            double vertical = ActualHeight - 2 * (inset + OutlineRadius);
            path = null;
            marker = null;
            if (horizontal <= 0 || vertical <= 0) return;

            path = new StreamGeometry();
            using (var figure = path.Open())
            {
                figure.BeginFigure(new Point(inset, ActualHeight - inset - OutlineRadius), false, false);
                figure.LineTo(new Point(inset, inset + OutlineRadius), true, false);
                figure.ArcTo(new Point(inset + OutlineRadius, inset), new Size(OutlineRadius, OutlineRadius),
                    0, false, SweepDirection.Clockwise, true, true);
                figure.LineTo(new Point(ActualWidth - inset - OutlineRadius, inset), true, true);
            }
            if (rotated)
                path.Transform = new RotateTransform(180, ActualWidth / 2, ActualHeight / 2);

            drawing.DrawGeometry(null, HoverArea, path);
            double arcLength = Math.PI * OutlineRadius / 2;
            double length = vertical + arcLength + horizontal;
            if (remaining > 0)
            {
                var pen = new Pen(color, stroke);
                if (remaining < 1)
                    pen.DashStyle = new DashStyle([length * remaining / stroke, length / stroke], 0);
                drawing.DrawGeometry(null, pen, path);
            }

            if (timeRemaining is not { } fraction) return;
            double distance = length * fraction;
            var cornerCenter = new Point(inset + OutlineRadius, inset + OutlineRadius);
            Point tip;
            Vector tangent;
            if (distance <= vertical)
            {
                tip = new Point(inset, cornerCenter.Y + vertical - distance);
                tangent = new Vector(0, -1);
            }
            else if (distance < vertical + arcLength)
            {
                double angle = (distance - vertical) / OutlineRadius;
                var radial = new Vector(-Math.Cos(angle), -Math.Sin(angle));
                tip = cornerCenter + OutlineRadius * radial;
                tangent = new Vector(-radial.Y, radial.X);
            }
            else
            {
                tip = new Point(cornerCenter.X + distance - vertical - arcLength, inset);
                tangent = new Vector(1, 0);
            }

            // The tip meets the stroke center. The base follows the tangent on the inside.
            var baseCenter = tip + 4 * new Vector(-tangent.Y, tangent.X);
            marker = new StreamGeometry { Transform = path.Transform };
            using (var tooth = marker.Open())
            {
                tooth.BeginFigure(tip, true, true);
                tooth.LineTo(baseCenter - 2.5 * tangent, true, false);
                tooth.LineTo(baseCenter + 2.5 * tangent, true, false);
            }
            drawing.DrawGeometry(ForegroundColor, null, marker);
        }
    }

    private void PlaceOnTaskbar()
    {
        if (!IsVisible || dragging) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (!GetWindowRect(handle, out var current)) return;
        if (!pinned) pinned = VirtualDesktops.TryPinWindow(handle);

        var primary = Forms.Screen.PrimaryScreen ?? Forms.Screen.FromHandle(handle);
        var display = primary;
        int width = current.Right - current.Left;
        int height = current.Bottom - current.Top;
        if (anchor is { } saved && width > 0 && height > 0)
        {
            anchor = null;
            var oldBounds = new Rectangle(saved.X - (legacyPosition ? width / 2 : 0),
                saved.Y - (legacyPosition ? height / 2 : 0), width, height);
            var oldDisplay = Array.Find(Forms.Screen.AllScreens, screen => screen.Bounds.Contains(oldBounds));
            if (oldDisplay is not null) SavePosition(oldDisplay, oldBounds);
        }

        if (relativePosition is { } position)
            display = Array.Find(Forms.Screen.AllScreens, screen => screen.DeviceName == position.Display) ?? primary;

        var bounds = display.Bounds;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        // The reference placement was 158 px from the left and 9 px from the bottom at 150%.
        int horizontal = (int)Math.Round(Math.Min(bounds.Width, (relativePosition?.Horizontal ?? 105) * dpi.DpiScaleX));
        int vertical = (int)Math.Round(Math.Min(bounds.Height, (relativePosition?.Vertical ?? 6) * dpi.DpiScaleY));
        int x = relativePosition?.Right == true ? bounds.Right - width - horizontal : bounds.Left + horizontal;
        int y = relativePosition?.Bottom != false ? bounds.Bottom - height - vertical : bounds.Top + vertical;
        x = Math.Clamp(x, bounds.Left, Math.Max(bounds.Left, bounds.Right - width));
        y = Math.Clamp(y, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - height));
        if (migrateBottomLeft && IsLoaded && width > 0 && height > 0 && display.DeviceName == relativePosition?.Display)
        {
            migrateBottomLeft = false;
            SavePosition(display, new Rectangle(x, y, width, height));
        }

        var edge = FindWindow("Shell_TrayWnd", null);
        if (!display.Primary)
        {
            edge = IntPtr.Zero;
            for (var secondary = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_SecondaryTrayWnd", null);
                secondary != IntPtr.Zero;
                secondary = FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null))
            {
                if (!GetWindowRect(secondary, out var bar) ||
                    Forms.Screen.FromRectangle(bar.Bounds).DeviceName != display.DeviceName) continue;
                edge = secondary;
                break;
            }
        }

        bool behindTaskbar = false;
        for (var above = GetWindow(handle, PreviousWindow); above != IntPtr.Zero; above = GetWindow(above, PreviousWindow))
        {
            if (above != edge) continue;
            behindTaskbar = true;
            break;
        }
        if (behindTaskbar || x != current.Left || y != current.Top)
            SetWindowPos(handle, TopmostWindow, x, y, 0, 0, NoSizeOrActivation);
    }

    private (System.Drawing.Point? Position, bool Legacy) ReadPosition()
    {
        try
        {
            string saved = File.ReadAllText(PositionFile);
            const string cornerPrefix = "corner:";
            if (saved.StartsWith(cornerPrefix, StringComparison.Ordinal))
            {
                var fields = saved[cornerPrefix.Length..].Split(',');
                if (fields.Length == 5 &&
                    bool.TryParse(fields[1], out bool right) &&
                    bool.TryParse(fields[2], out bool bottom) &&
                    double.TryParse(fields[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double horizontal) &&
                    double.TryParse(fields[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double vertical) &&
                    double.IsFinite(horizontal) && horizontal >= 0 && double.IsFinite(vertical) && vertical >= 0)
                    relativePosition = (fields[0], right, bottom, horizontal, vertical);
                return (null, false);
            }

            const string relativePrefix = "bottom-left:";
            if (saved.StartsWith(relativePrefix, StringComparison.Ordinal))
            {
                var fields = saved[relativePrefix.Length..].Split(',');
                if (fields.Length == 3 &&
                    double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double left) &&
                    double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double bottom) &&
                    double.IsFinite(left) && left >= 0 && double.IsFinite(bottom) && bottom >= 0)
                {
                    relativePosition = (fields[0], false, true, left, bottom);
                    migrateBottomLeft = true;
                }
                return (null, false);
            }

            const string prefix = "top-left:";
            bool legacy = !saved.StartsWith(prefix, StringComparison.Ordinal);
            var parts = (legacy ? saved : saved[prefix.Length..]).Split(',');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) &&
                int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
                return (new System.Drawing.Point(x, y), legacy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { }
        return (null, false);
    }

    private void SavePosition(Forms.Screen screen, Rectangle position)
    {
        anchor = null;
        migrateBottomLeft = false;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        int left = position.Left - screen.Bounds.Left;
        int right = screen.Bounds.Right - position.Right;
        int top = position.Top - screen.Bounds.Top;
        int bottom = screen.Bounds.Bottom - position.Bottom;
        double horizontal = Math.Max(0, Math.Min(left, right)) / dpi.DpiScaleX;
        double vertical = Math.Max(0, Math.Min(top, bottom)) / dpi.DpiScaleY;
        relativePosition = (screen.DeviceName, right < left, bottom < top, horizontal, vertical);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PositionFile)!);
            File.WriteAllText(PositionFile, FormattableString.Invariant(
                $"corner:{screen.DeviceName},{right < left},{bottom < top},{horizontal},{vertical}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Rectangle Bounds => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string? title);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetWindowRect(IntPtr window, out WindowRect rect);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(IntPtr window, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowLongW(IntPtr window, int index, int value);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
