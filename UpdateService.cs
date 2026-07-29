using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IMVUpIDResolver;

internal sealed class UpdateCheckResult
{
    public bool UpdateAvailable { get; init; }
    public bool CanDownload { get; init; }
    public Version? RemoteVersion { get; init; }
    public string DownloadUrl { get; init; } = "";
    public string ReleaseNotes { get; init; } = "";
    public string? Error { get; init; }
}

internal static class UpdateService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("IMVUpIDResolver-Updater/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await Http.GetAsync(AppVersion.ReleasesApiUrl, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult
                {
                    Error = $"GitHub releases HTTP {(int)response.StatusCode}"
                };
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
            var notes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? "" : "";
            var remote = ParseVersion(tag);
            if (remote == null)
                return new UpdateCheckResult { Error = "Could not parse release version" };

            string downloadUrl = "";
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl = url;
                        break;
                    }
                }
            }

            bool available = remote > AppVersion.Current;
            return new UpdateCheckResult
            {
                UpdateAvailable = available,
                CanDownload = available && !string.IsNullOrEmpty(downloadUrl),
                RemoteVersion = remote,
                DownloadUrl = downloadUrl,
                ReleaseNotes = notes.Length > 400 ? notes[..400] + "…" : notes
            };
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult { Error = ex.Message };
        }
    }

    public static async Task<(string? Path, string? Error)> DownloadUpdateAsync(
        string downloadUrl,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        try
        {
            progress?.Report("Downloading update…");
            var bytes = await Http.GetByteArrayAsync(downloadUrl, ct).ConfigureAwait(false);
            var dir = Path.Combine(Path.GetTempPath(), "IMVUpIDResolver-update");
            Directory.CreateDirectory(dir);
            var zipPath = Path.Combine(dir, "update.zip");
            await File.WriteAllBytesAsync(zipPath, bytes, ct).ConfigureAwait(false);
            progress?.Report("Download complete.");
            return (zipPath, null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    public static bool TryScheduleApplyAndRestart(string zipPath, out string? error)
    {
        error = null;
        try
        {
            var appDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
            var exeName = "IMVUpIDResolver.exe";
            var bat = Path.Combine(Path.GetTempPath(), "imvu-pid-resolver-apply-update.bat");
            var extractDir = Path.Combine(Path.GetTempPath(), "IMVUpIDResolver-update-extract");

            var script = $"""
                @echo off
                timeout /t 2 /nobreak >nul
                if exist "{extractDir}" rmdir /s /q "{extractDir}"
                mkdir "{extractDir}"
                tar -xf "{zipPath}" -C "{extractDir}" 2>nul
                if errorlevel 1 powershell -NoProfile -Command "Expand-Archive -LiteralPath '{zipPath}' -DestinationPath '{extractDir}' -Force"
                xcopy /y /e /i "{extractDir}\*" "{appDir}\"
                start "" "{appDir}\{exeName}"
                del "%~f0"
                """;

            File.WriteAllText(bat, script);
            Process.Start(new ProcessStartInfo
            {
                FileName = bat,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static void OpenReleasesPage()
    {
        Process.Start(new ProcessStartInfo(AppVersion.ReleasesPageUrl) { UseShellExecute = true });
    }

    private static Version? ParseVersion(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var m = Regex.Match(tag, @"(\d+)\.(\d+)(?:\.(\d+))?");
        if (!m.Success) return null;
        var major = int.Parse(m.Groups[1].Value);
        var minor = int.Parse(m.Groups[2].Value);
        var build = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
        return new Version(major, minor, build);
    }
}
