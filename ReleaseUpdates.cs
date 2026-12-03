using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace TokenMonitor;

static class ReleaseUpdates
{
    private const string Repository = "nikmedoed/token_monitor";
    private const string Releases = "https://github.com/" + Repository + "/releases";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(3) };
    private static readonly Version Current = typeof(ReleaseUpdates).Assembly.GetName().Version!;

    public static bool Enabled => Current != new Version(0, 0, 0, 0) &&
        Environment.GetEnvironmentVariable("CODEX_LIVE_MONITOR_STARTUP") is null;

    public sealed record Update(string Tag, string? InstallerName, string? Digest)
    {
        public string Page => Releases + "/tag/" + Tag;
    }

    public static async Task<Update?> Check()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd("CodexLiveMonitor/" + Current.ToString(3));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Http.SendAsync(request);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("No accessible release.");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var release = document.RootElement;
        var tag = release.GetProperty("tag_name").GetString();
        if (tag is null || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision >= 0 || tag != "v" + version.ToString(3) ||
            new Version(version.Major, version.Minor, version.Build, 0) <= Current)
            return null;

        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Codex Live Monitor");
        if (!string.Equals(key?.GetValue("InstalledExecutable") as string, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            return new Update(tag, null, null);

        var runtime = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";
        var name = $"TokenMonitor-{tag}-{runtime}-setup.exe";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != name || !asset.TryGetProperty("digest", out var item))
                continue;
            var digest = item.GetString();
            if (digest is { Length: 71 } && digest.StartsWith("sha256:", StringComparison.Ordinal) &&
                digest[7..].All(Uri.IsHexDigit))
                return new Update(tag, name, digest[7..]);
        }
        return new Update(tag, null, null);
    }

    public static async Task LaunchInstaller(Update update, bool compactOnly)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Codex Live Monitor", "Updates");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "TokenMonitor-update.exe");
        var download = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            using (var input = await Http.GetStreamAsync($"{Releases}/download/{update.Tag}/{update.InstallerName}"))
            using (var output = File.Create(download))
                await input.CopyToAsync(output);
            using (var installer = File.OpenRead(download))
            {
                var digest = Convert.ToHexString(await SHA256.HashDataAsync(installer));
                if (!string.Equals(digest, update.Digest, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The installer checksum did not match GitHub Releases.");
            }
            File.Move(download, file, overwrite: true);

            var start = new ProcessStartInfo(file) { UseShellExecute = false };
            start.ArgumentList.Add("/VERYSILENT");
            start.ArgumentList.Add("/SUPPRESSMSGBOXES");
            start.ArgumentList.Add("/NORESTART");
            start.ArgumentList.Add("/SP-");
            start.ArgumentList.Add("/DIR=" + Path.GetDirectoryName(Environment.ProcessPath));
            start.ArgumentList.Add($"/TOKENMONITORUPDATE={Environment.ProcessId}");
            if (compactOnly) start.ArgumentList.Add("/TOKENMONITORCOMPACT=1");
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Setup could not start.");
        }
        finally
        {
            try { File.Delete(download); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
