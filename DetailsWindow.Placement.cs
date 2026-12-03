using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace TokenMonitor;

sealed partial class DetailsWindow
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
    private const double DefaultRightMargin = 20;
    private const double DefaultBottomMargin = 16;

    private System.Windows.Forms.Screen? anchorScreen;
    private System.Drawing.Point corner;
    private bool anchorRight;
    private bool anchorBottom;
    private Point? moveOrigin;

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
        WindowStartupLocation = WindowStartupLocation.Manual;
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source)
                source.AddHook(SavePositionAfterMove);
        };
        Loaded += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            var primary = System.Windows.Forms.Screen.PrimaryScreen ??
                System.Windows.Forms.Screen.FromHandle(handle);
            var dpi = VisualTreeHelper.GetDpi(this);
            if (position is { } saved && saved.Display is not null)
            {
                anchorScreen = Array.Find(System.Windows.Forms.Screen.AllScreens,
                    screen => screen.DeviceName == saved.Display) ?? primary;
                var area = anchorScreen.WorkingArea;
                anchorRight = saved.Right;
                anchorBottom = saved.Bottom;
                corner = new System.Drawing.Point(
                    anchorRight ? area.Right - Math.Clamp(saved.Point.X, 0, area.Width) : area.Left + Math.Clamp(saved.Point.X, 0, area.Width),
                    anchorBottom ? area.Bottom - Math.Clamp(saved.Point.Y, 0, area.Height) : area.Top + Math.Clamp(saved.Point.Y, 0, area.Height));
            }
            else if (position is { } legacy)
            {
                var savedPoint = legacy.Point;
                var screen = System.Windows.Forms.Screen.FromPoint(savedPoint);
                var area = screen.WorkingArea;
                int width = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
                int height = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
                int x = Math.Clamp(savedPoint.X, area.Left, Math.Max(area.Left, area.Right - width));
                int y = Math.Clamp(savedPoint.Y, area.Top, Math.Max(area.Top, area.Bottom - height));
                CaptureCorner(screen, x, y, width, height);
                SaveCorner(screen);
            }
            else
            {
                anchorScreen = primary;
                anchorRight = anchorBottom = true;
                corner = new System.Drawing.Point(
                    primary.WorkingArea.Right - (int)Math.Round(DefaultRightMargin * dpi.DpiScaleX),
                    primary.WorkingArea.Bottom - (int)Math.Round(DefaultBottomMargin * dpi.DpiScaleY));
            }

            RefreshPlacement();
        };
        SizeChanged += (_, _) => PlaceAtCorner();
        StateChanged += (_, _) => PlaceAtCorner();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(RefreshPlacement));
    }

    private void CaptureCorner(System.Windows.Forms.Screen screen, int x, int y, int width, int height)
    {
        anchorScreen = screen;
        var area = screen.WorkingArea;
        anchorRight = area.Right - (x + width) < x - area.Left;
        anchorBottom = area.Bottom - (y + height) < y - area.Top;
        corner = new System.Drawing.Point(anchorRight ? x + width : x, anchorBottom ? y + height : y);
    }

    private double MaxBodyHeight()
    {
        var screen = anchorScreen ?? System.Windows.Forms.Screen.PrimaryScreen;
        if (screen is null) return SystemParameters.WorkArea.Height - 38;
        var area = screen.WorkingArea;
        int height = anchorScreen is null ? area.Height :
            anchorBottom ? corner.Y - area.Top : area.Bottom - corner.Y;
        return Math.Max(100, height / VisualTreeHelper.GetDpi(this).DpiScaleY - 38);
    }

    private void RefreshPlacement()
    {
        if (!IsLoaded) return;
        if (detailsScroll is not null) detailsScroll.MaxHeight = MaxBodyHeight();
        updateStatisticsLayout?.Invoke();
        PlaceAtCorner();
    }

    private void PlaceAtCorner()
    {
        if (!IsLoaded || anchorScreen is null || moveOrigin is not null || WindowState != WindowState.Normal) return;

        var area = anchorScreen.WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        int width = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        int x = Math.Clamp(anchorRight ? corner.X - width : corner.X, area.Left, Math.Max(area.Left, area.Right - width));
        int y = Math.Clamp(anchorBottom ? corner.Y - height : corner.Y, area.Top, Math.Max(area.Top, area.Bottom - height));
        var origin = PointToScreen(new Point());
        if (origin.X != x || origin.Y != y)
            SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, x, y, 0, 0, MoveWithoutResizingOrActivating);
    }

    private IntPtr SavePositionAfterMove(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == ExitSizeMove && WindowState != WindowState.Normal) moveOrigin = null;
        if (!IsLoaded || WindowState != WindowState.Normal) return IntPtr.Zero;
        if (message == EnterSizeMove) moveOrigin = PointToScreen(new Point());
        if (message != ExitSizeMove) return IntPtr.Zero;

        var origin = PointToScreen(new Point());
        var previous = moveOrigin;
        moveOrigin = null;
        if (previous is null || origin == previous) return IntPtr.Zero;

        var dpi = VisualTreeHelper.GetDpi(this);
        int width = (int)Math.Round(Math.Min(ActualWidth, DetailsWidth) * dpi.DpiScaleX);
        int height = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        int x = (int)Math.Round(origin.X) +
            (showStatistics && anchorRight ? (int)Math.Round(ActualWidth * dpi.DpiScaleX) - width : 0);
        int y = (int)Math.Round(origin.Y);
        var screen = System.Windows.Forms.Screen.FromRectangle(new System.Drawing.Rectangle(x, y, width, height));
        CaptureCorner(screen, x, y, width, height);
        RefreshPlacement();
        SaveCorner(screen);
        return IntPtr.Zero;
    }

    private void SaveCorner(System.Windows.Forms.Screen screen)
    {
        var area = screen.WorkingArea;
        int horizontal = Math.Max(0, anchorRight ? area.Right - corner.X : corner.X - area.Left);
        int vertical = Math.Max(0, anchorBottom ? area.Bottom - corner.Y : corner.Y - area.Top);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PositionFile)!);
            File.WriteAllText(PositionFile, FormattableString.Invariant(
                $"{screen.DeviceName},{anchorRight},{anchorBottom},{horizontal},{vertical}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { }
    }

    private static (System.Drawing.Point Point, string? Display, bool Right, bool Bottom)? ReadPosition()
    {
        try
        {
            var parts = File.ReadAllText(PositionFile).Split(',');
            if (parts.Length == 5 &&
                bool.TryParse(parts[1], out bool right) &&
                bool.TryParse(parts[2], out bool bottom) &&
                int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int horizontal) &&
                int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int vertical))
                return (new System.Drawing.Point(horizontal, vertical), parts[0], right, bottom);
            if (parts.Length == 2 &&
                int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) &&
                int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
                return (new System.Drawing.Point(x, y), null, false, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { }
        return null;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
