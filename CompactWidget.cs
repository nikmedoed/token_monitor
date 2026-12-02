using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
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

    private Point? press;
    private System.Drawing.Point? anchor;
    private (string Display, double Left, double Bottom)? relativePosition;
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
        ToolTip = T("WidgetTooltip");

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
        var contextRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        contextRow.Children.Add(Label(T("ShortContext").TrimEnd() + " ", 11, MutedColor));
        string value = share.Length > 0 ? $"{context} \u00B7 {share}" : context;
        contextRow.Children.Add(Label(value, 11, fill >= .8 ? Amber : ForegroundColor, bold: true));
        if (alert.Length > 0) contextRow.Children.Add(Label("  !", 11, Amber, bold: true));
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var five = quota?.Five;
        double? remaining = RemainingPercent(five, now);
        AddQuota(T("ShortFiveHours"), remaining);
        double? forecast = error ? null : snapshot?.RemainingRequests(remaining, five, weekly: false);
        if (forecast is { } count)
            row.Children.Add(Label(" " + T("EstimatedRequests", count), 11, MutedColor));
        row.Children.Add(Label("  |  ", 11, MutedColor));
        AddQuota(T("ShortSevenDays"), RemainingPercent(quota?.Week, now));
        var rows = new StackPanel();
        rows.Children.Add(contextRow);
        rows.Children.Add(row);
        Content = new Border
        {
            Background = BackgroundColor, BorderBrush = ColorOf("#354659"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1), Child = rows
        };
        string tooltip = alert.Length == 0 ? T("WidgetTooltip") : alert;
        ToolTip = forecast is not null
            ? tooltip + "\n" + T("QuotaEstimateTooltip") : tooltip;

        void AddQuota(string title, double? percent)
        {
            row.Children.Add(Label(title.TrimEnd() + " ", 11, MutedColor));
            row.Children.Add(Label(percent is { } value ? value.ToString("0.#", FormattingCulture) + "%" : "\u2014",
                11, percent is null ? MutedColor : percent <= 15 ? Amber : Mint, bold: true));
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
        int x = bounds.Left + (int)Math.Round(Math.Min(bounds.Width, (relativePosition?.Left ?? 105) * dpi.DpiScaleX));
        int y = bounds.Bottom - height - (int)Math.Round(Math.Min(bounds.Height, (relativePosition?.Bottom ?? 6) * dpi.DpiScaleY));
        x = Math.Clamp(x, bounds.Left, Math.Max(bounds.Left, bounds.Right - width));
        y = Math.Clamp(y, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - height));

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
            const string relativePrefix = "bottom-left:";
            if (saved.StartsWith(relativePrefix, StringComparison.Ordinal))
            {
                var fields = saved[relativePrefix.Length..].Split(',');
                if (fields.Length == 3 &&
                    double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double left) &&
                    double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double bottom) &&
                    double.IsFinite(left) && left >= 0 && double.IsFinite(bottom) && bottom >= 0)
                    relativePosition = (fields[0], left, bottom);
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
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        double left = Math.Max(0, position.Left - screen.Bounds.Left) / dpi.DpiScaleX;
        double bottom = Math.Max(0, screen.Bounds.Bottom - position.Bottom) / dpi.DpiScaleY;
        relativePosition = (screen.DeviceName, left, bottom);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PositionFile)!);
            File.WriteAllText(PositionFile, FormattableString.Invariant($"bottom-left:{screen.DeviceName},{left},{bottom}"));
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
