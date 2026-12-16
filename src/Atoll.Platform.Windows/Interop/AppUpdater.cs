using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace Atoll.Platform.Windows.Interop;

public sealed record UpdateInfo(Version Version, string Tag, string ZipUrl);

/// <summary>
/// Self-update from the repo's GitHub Releases: checks the latest release,
/// downloads its <c>Atoll-Windows-vX.Y.Z-win-x64.zip</c>, swaps the running
/// exe (a running exe can be renamed, not overwritten) and restarts.
/// Only the published single-file exe updates itself; dev builds don't.
/// </summary>
public sealed class AppUpdater
{
    private const string Repo = "anidinmunyanziza-coder/windows-notch";
    private const string LatestApi = $"https://api.github.com/repos/{Repo}/releases/latest";
    public const string ReleasesPage = $"https://github.com/{Repo}/releases";
    private const string DownloadPrefix = $"https://github.com/{Repo}/releases/download/";

    public static AppUpdater Shared { get; } = new();

    private static readonly HttpClient Http = CreateClient();
    private bool _installing;

    /// <summary>A newer release was found. Raised on the UI thread.</summary>
    public event Action<UpdateInfo>? Available;
    /// <summary>Progress and results to show on the notch. Raised on the UI thread.</summary>
    public event Action<string>? Status;

    public UpdateInfo? Pending { get; private set; }

    public static Version CurrentVersion { get; } = ReadCurrentVersion();

    /// <summary>The published single-file exe has no Atoll.App.dll beside it.</summary>
    public static bool CanSelfUpdate =>
        Environment.ProcessPath is { } exe
        && Path.GetFileName(exe).Equals("Atoll.App.exe", StringComparison.OrdinalIgnoreCase)
        && !File.Exists(Path.Combine(AppContext.BaseDirectory, "Atoll.App.dll"));

    /// <summary>"v1.3.0" / "1.3" → 1.3.0; null if it isn't a version tag.</summary>
    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var t = tag.Trim().TrimStart('v', 'V');
        var plus = t.IndexOfAny(new[] { '+', '-' });
        if (plus >= 0) t = t[..plus];
        if (!Version.TryParse(t, out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    public static bool IsNewer(Version candidate, Version current) =>
        candidate > new Version(current.Major, current.Minor, Math.Max(0, current.Build));

    /// <summary>Asks GitHub for the latest release. <paramref name="manual"/>
    /// also reports "up to date" and errors.</summary>
    public async Task<UpdateInfo?> CheckAsync(bool manual)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestApi);
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var res = await Http.SendAsync(req);
            res.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            var tag = root.GetProperty("tag_name").GetString();
            var version = ParseTag(tag);
            var zip = root.GetProperty("assets").EnumerateArray()
                .Select(a => (Name: a.GetProperty("name").GetString() ?? "", Url: a.GetProperty("browser_download_url").GetString() ?? ""))
                .FirstOrDefault(a => a.Name.StartsWith("Atoll-Windows-", StringComparison.OrdinalIgnoreCase)
                                     && a.Name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase));

            if (version is null || !IsNewer(version, CurrentVersion))
            {
                Log($"Update check: up to date ({CurrentVersion.ToString(3)}, latest {tag})");
                if (manual) Report($"Atoll {CurrentVersion.ToString(3)} is up to date");
                return null;
            }
            if (string.IsNullOrEmpty(zip.Url) || !zip.Url.StartsWith(DownloadPrefix, StringComparison.Ordinal))
            {
                Log($"Update check: {tag} has no Windows zip yet");
                if (manual) Report($"{tag} has no Windows download yet");
                return null;
            }

            var info = new UpdateInfo(version, tag!, zip.Url);
            Pending = info;
            Log($"Update check: {tag} available");
            OnUi(() => Available?.Invoke(info));
            return info;
        }
        catch (Exception ex)
        {
            Log($"Update check failed: {ex.Message}");
            if (manual) Report("Couldn't check for updates");
            return null;
        }
    }

    /// <summary>Downloads the pending release, swaps the exe and restarts.</summary>
    public async Task InstallAsync()
    {
        if (Pending is not { } info || _installing) return;
        if (!CanSelfUpdate)
        {
            OpenReleasesPage();
            return;
        }
        _installing = true;
        var exe = Environment.ProcessPath!;
        var old = exe + ".old";
        var dir = Path.Combine(DownloadRoot, info.Version.ToString(3));
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            Directory.CreateDirectory(dir);

            var zipPath = Path.Combine(dir, "update.zip");
            await DownloadAsync(info.ZipUrl, zipPath);
            Report("Installing update…");
            ZipFile.ExtractToDirectory(zipPath, Path.Combine(dir, "x"));
            var fresh = Directory.GetFiles(Path.Combine(dir, "x"), "Atoll.App.exe", SearchOption.AllDirectories).FirstOrDefault()
                ?? throw new InvalidDataException("the zip has no Atoll.App.exe");

            // The exe must say it is the version the release claims.
            var stamped = ParseTag(FileVersionInfo.GetVersionInfo(fresh).ProductVersion);
            if (stamped != info.Version)
                throw new InvalidDataException($"the exe says {stamped?.ToString(3) ?? "no version"}, expected {info.Version.ToString(3)}");

            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            try { File.Copy(fresh, exe); }
            catch { File.Move(old, exe); throw; }

            Log($"Updated to {info.Tag}; restarting");
            Process.Start(new ProcessStartInfo(exe, $"--wait-pid {Environment.ProcessId}") { UseShellExecute = false });
            OnUi(() => Application.Current?.Shutdown());
        }
        catch (UnauthorizedAccessException ex)
        {
            Log($"Update failed: {ex.Message}");
            Report("Can't update here: move Atoll out of Program Files");
            _installing = false;
        }
        catch (Exception ex)
        {
            Log($"Update failed: {ex.Message}");
            Report("Update failed");
            _installing = false;
        }
        finally
        {
            // The new exe is already copied into place; drop the download.
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { /* next launch */ }
        }
    }

    private static string DownloadRoot => Path.Combine(Path.GetTempPath(), "AtollUpdate");

    /// <summary>Removes the previous exe and any download left by the last
    /// update.</summary>
    public static void CleanupOld()
    {
        try { if (Directory.Exists(DownloadRoot)) Directory.Delete(DownloadRoot, recursive: true); } catch { /* in use */ }
        if (Environment.ProcessPath is not { } exe) return;
        try { File.Delete(exe + ".old"); } catch { /* still locked; next launch */ }
    }

    /// <summary>A restart after an update waits for the old process to exit,
    /// so the single-instance check doesn't turn the new one away.</summary>
    public static void WaitForPreviousInstance(string[] args)
    {
        var i = Array.IndexOf(args, "--wait-pid");
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out var pid)) return;
        try { Process.GetProcessById(pid).WaitForExit(15000); } catch { /* already gone */ }
    }

    public static void OpenReleasesPage()
    {
        try { Process.Start(new ProcessStartInfo(ReleasesPage) { UseShellExecute = true }); }
        catch { /* no browser */ }
    }

    private async Task DownloadAsync(string url, string path)
    {
        using var res = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        res.EnsureSuccessStatusCode();
        var total = res.Content.Headers.ContentLength;
        await using var src = await res.Content.ReadAsStreamAsync();
        await using var dst = File.Create(path);
        var buffer = new byte[81920];
        long done = 0;
        var lastPct = -1;
        int n;
        while ((n = await src.ReadAsync(buffer)) > 0)
        {
            await dst.WriteAsync(buffer.AsMemory(0, n));
            done += n;
            var pct = total is > 0 ? (int)(done * 100 / total.Value) : -1;
            if (pct / 10 != lastPct / 10)
            {
                lastPct = pct;
                Report(pct >= 0 ? $"Downloading update {pct}%" : "Downloading update…");
            }
        }
    }

    private void Report(string text) => OnUi(() => Status?.Invoke(text));

    private static void OnUi(Action a)
    {
        var d = Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) a();
        else d.BeginInvoke(a);
    }

    private static void Log(string text) =>
        Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] INFO  {text}");

    private static Version ReadCurrentVersion()
    {
        var info = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return ParseTag(info) ?? new Version(0, 0, 0);
    }

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Atoll-Windows-Updater");
        return http;
    }
}
