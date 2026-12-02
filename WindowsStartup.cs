using System;
using System.IO;
using Microsoft.Win32;

namespace TokenMonitor;

static class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "CodexLiveMonitor";

    private static string Command =>
        Environment.GetEnvironmentVariable("CODEX_LIVE_MONITOR_STARTUP") ??
        $"\"{Environment.ProcessPath ?? throw new InvalidOperationException("Executable path unavailable.")}\" --startup";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey)
            ?? throw new IOException("Unable to open the current user's startup registry key.");
        if (enabled)
            key.SetValue(ValueName, Command, RegistryValueKind.String);
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
