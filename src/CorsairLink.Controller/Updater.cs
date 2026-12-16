using CorsairLink;
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace CorsairLink.Controller;

/// <summary>A newer release found on GitHub.</summary>
public sealed record UpdateInfo(string Version, string Name, string Notes, string PageUrl, string AssetUrl, long Size, string? Sha256, string? PublishedAt);

/// <summary>
/// Self-update from the GitHub releases of <see cref="Repo"/>: looks for a release newer than the running build,
/// shows its notes in the UI banner and, when the user accepts, downloads the zip asset, verifies it, and
/// swaps the files after this process exits (a hidden PowerShell script copies them over and restarts the app).
/// </summary>
public static class Updater
{
    public const string Repo = "SegadFirst/CorsairLinkController";

    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);

    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static ILogger? _logger;
    private static System.Threading.Timer? _timer;
    private static volatile bool _installing;

    /// <summary>Raised (on a worker thread) when a newer release is found.</summary>
    public static event Action<UpdateInfo>? UpdateFound;

    public static UpdateInfo? Latest { get; private set; }

    /// <summary>Last successful contact with GitHub (UTC).</summary>
    public static DateTime? LastChecked { get; private set; }

    /// <summary>Whether the background check (start-up + every 6 h) runs; saved in app-settings.json.</summary>
    public static bool AutoCheck { get; private set; } = LoadAutoCheck();

    private static string SettingsPath => Path.Combine(AppPaths.DataDirectory, "app-settings.json");

    private static bool LoadAutoCheck()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
                if (doc.RootElement.TryGetProperty("autoUpdateCheck", out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    return v.GetBoolean();
                }
            }
        }
        catch
        {
            // unreadable settings: keep the default
        }

        return true;
    }

    public static void SetAutoCheck(bool on)
    {
        AutoCheck = on;
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new { autoUpdateCheck = on }));
        }
        catch (Exception ex)
        {
            _logger?.Warning("Update", "Could not save app-settings.json.", ex);
        }
    }

    /// <summary>The running version as x.y.z.</summary>
    public static Version Current { get; } = Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0));

    public static string CurrentText => Current.ToString(3);

    public static void Start(ILogger logger)
    {
        _logger = logger;
        _timer = new System.Threading.Timer(async _ => { if (AutoCheck) { await CheckAsync(); } }, null, FirstCheckDelay, CheckEvery);
    }

    /// <summary>Asks GitHub for the latest release. Returns it if it is newer than this build, otherwise null.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        if (_installing || !await Gate.WaitAsync(0, ct))
        {
            return Latest;
        }

        try
        {
            using var response = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                LastChecked = DateTime.UtcNow;
                return null; // no release published yet
            }

            response.EnsureSuccessStatusCode();
            LastChecked = DateTime.UtcNow;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var info = Parse(doc.RootElement);
            if (info is null || !Version.TryParse(info.Version, out var remote) || Normalize(remote) <= Current)
            {
                return null;
            }

            var isNew = Latest?.Version != info.Version;
            Latest = info;
            if (isNew)
            {
                _logger?.Info("Update", $"Update available: {CurrentText} -> {info.Version}");
                UpdateFound?.Invoke(info);
            }

            return info;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.Warning("Update", "Could not check for updates.", ex);
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static UpdateInfo? Parse(JsonElement release)
    {
        var tag = release.GetProperty("tag_name").GetString() ?? "";
        var version = tag.TrimStart('v', 'V');
        var cut = version.IndexOfAny(['-', '+']);
        if (cut >= 0)
        {
            version = version[..cut];
        }

        if (!release.TryGetProperty("assets", out var assets))
        {
            return null;
        }

        JsonElement? best = null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && (best is null || name.Contains("Comet", StringComparison.OrdinalIgnoreCase) || name.Contains("CorsairLinkController", StringComparison.OrdinalIgnoreCase)))
            {
                best = asset;
            }
        }

        if (best is not { } zip)
        {
            return null; // a release without the app zip is not an update
        }

        var url = zip.GetProperty("browser_download_url").GetString() ?? "";
        if (!url.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase))
        {
            return null; // only ever download from this repository's releases
        }

        string? sha = null;
        if (zip.TryGetProperty("digest", out var digest) && digest.GetString() is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            sha = d[7..];
        }

        return new UpdateInfo(
            version,
            release.TryGetProperty("name", out var n) && !string.IsNullOrWhiteSpace(n.GetString()) ? n.GetString()! : tag,
            release.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
            release.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "",
            url,
            zip.TryGetProperty("size", out var s) ? s.GetInt64() : 0,
            sha,
            release.TryGetProperty("published_at", out var p) ? p.GetString() : null);
    }

    /// <summary>
    /// Downloads and verifies the release, then starts the installer script. The caller must exit the app right after
    /// this returns so the script can replace the files.
    /// </summary>
    public static async Task StageAndLaunchAsync(UpdateInfo info, IProgress<int> progress, CancellationToken ct = default)
    {
        _installing = true;
        try
        {
            var work = Path.Combine(Path.GetTempPath(), "CorsairLinkUpdate", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var zipPath = Path.Combine(work, "update.zip");

            using (var response = await Http.GetAsync(info.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? info.Size;
                await using var input = await response.Content.ReadAsStreamAsync(ct);
                await using var output = File.Create(zipPath);
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    if (total > 0)
                    {
                        progress.Report((int)(done * 100 / total));
                    }
                }
            }

            if (info.Sha256 is { } expected)
            {
                await using var file = File.OpenRead(zipPath);
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(file, ct));
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("La descarga está corrupta (la suma SHA-256 no coincide). No se ha instalado nada.");
                }
            }

            var staged = Path.Combine(work, "files");
            ZipFile.ExtractToDirectory(zipPath, staged);
            var root = FindAppRoot(staged) ?? throw new InvalidDataException("El zip no contiene CorsairLinkController.exe. No se ha instalado nada.");
            File.Delete(zipPath);

            var script = Path.Combine(work, "install.ps1");
            File.WriteAllText(script, InstallScript, new System.Text.UTF8Encoding(true));

            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("No encuentro el ejecutable actual.");
            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-ProcId", Environment.ProcessId.ToString(), "-Source", root, "-Target", AppContext.BaseDirectory.TrimEnd('\\'), "-Exe", exe, "-Work", work, "-Log", AppPaths.LogPath })
            {
                start.ArgumentList.Add(arg);
            }

            Process.Start(start);
            _logger?.Info("Update", $"Installing {info.Version}: the app closes now and the installer script copies the files and restarts it.");
        }
        catch
        {
            _installing = false;
            throw;
        }
    }

    private static string? FindAppRoot(string dir)
    {
        if (File.Exists(Path.Combine(dir, "CorsairLinkController.exe")))
        {
            return dir;
        }

        foreach (var sub in Directory.GetDirectories(dir))
        {
            if (File.Exists(Path.Combine(sub, "CorsairLinkController.exe")))
            {
                return sub;
            }
        }

        return null;
    }

    private static Version Normalize(Version v) => new(Math.Max(v.Major, 0), Math.Max(v.Minor, 0), Math.Max(v.Build, 0));

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CorsairLinkController", "1"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    }

    // waits for the app to exit, copies the new files over the install folder (user data lives in ProgramData, untouched), restarts it
    private const string InstallScript = """
        param([int]$ProcId, [string]$Source, [string]$Target, [string]$Exe, [string]$Work, [string]$Log)
        function Note($m) { try { Add-Content -Path $Log -Value ("{0:yyyy-MM-dd HH:mm:ss.fff} [INF] Update: {1}" -f (Get-Date), $m) } catch {} }
        try { Wait-Process -Id $ProcId -Timeout 90 -ErrorAction SilentlyContinue } catch {}
        Start-Sleep -Seconds 1
        robocopy $Source $Target /E /R:10 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { Note "copy failed (robocopy $LASTEXITCODE); starting the previous files again" } else { Note "files updated" }
        Start-Process -FilePath $Exe -WorkingDirectory $Target
        Start-Sleep -Seconds 2
        Remove-Item -Path $Work -Recurse -Force -ErrorAction SilentlyContinue
        """;
}
