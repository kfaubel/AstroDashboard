using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AstroDashboard.Services;

/// <summary>
/// Describes an available AstroDashboard release.
/// </summary>
public sealed record ReleaseUpdate(
    Version Version,
    string TagName,
    string Name,
    string ReleasePageUrl,
    ReleaseAsset InstallerAsset);

/// <summary>
/// Describes a downloadable release asset.
/// </summary>
public sealed record ReleaseAsset(
    string Name,
    string DownloadUrl,
    long Size,
    string? Sha256);

/// <summary>
/// Checks GitHub Releases and downloads a newer AstroDashboard installer.
/// </summary>
public sealed class ReleaseUpdateService : IDisposable
{
    private const string ReleasesApiUrl = "https://api.github.com/repos/kfaubel/AstroDashboard/releases/latest";
    private readonly HttpClient _httpClient;

    public ReleaseUpdateService()
    {
        _httpClient = new HttpClient();
        _httpClient.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("AstroDashboard", GetCurrentVersion().ToString()));
        _httpClient.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    /// <summary>
    /// Returns the current application version.
    /// </summary>
    public static Version GetCurrentVersion()
    {
        var assemblyVersion = Assembly.GetEntryAssembly()?.GetName().Version;
        if (assemblyVersion != null)
        {
            var normalized = new Version(
                assemblyVersion.Major,
                assemblyVersion.Minor,
                assemblyVersion.Build >= 0 ? assemblyVersion.Build : 0);
            return normalized;
        }

        return new Version(0, 0, 0);
    }

    /// <summary>
    /// Checks the latest GitHub release for a newer installer.
    /// </summary>
    public async Task<ReleaseUpdate?> CheckForUpdateAsync(CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(ReleasesApiUrl, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var release = await JsonSerializer.DeserializeAsync<GitHubRelease>(
            stream,
            cancellationToken: cancellationToken);

        if (release == null)
        {
            return null;
        }

        var tagName = release.TagName?.Trim();
        if (string.IsNullOrWhiteSpace(tagName) ||
            !TryParseVersion(tagName, out var availableVersion))
        {
            return null;
        }

        if (availableVersion <= GetCurrentVersion())
        {
            return null;
        }

        var installer = release.Assets
            .Where(asset =>
                asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                asset.Name.Contains("AstroDashboard-Setup-", StringComparison.OrdinalIgnoreCase))
            .Select(asset => new ReleaseAsset(
                asset.Name,
                asset.BrowserDownloadUrl,
                asset.Size,
                asset.Digest))
            .OrderByDescending(asset => asset.Size)
            .FirstOrDefault();

        if (installer == null)
        {
            return null;
        }

        return new ReleaseUpdate(
            availableVersion,
            tagName,
            string.IsNullOrWhiteSpace(release.Name) ? tagName : release.Name,
            release.HtmlUrl ?? $"https://github.com/kfaubel/AstroDashboard/releases/tag/{tagName}",
            installer);
    }

    /// <summary>
    /// Determines whether an available version is newer than the current version.
    /// </summary>
    public static bool IsNewerVersion(Version currentVersion, Version availableVersion)
    {
        return availableVersion > currentVersion;
    }

    /// <summary>
    /// Parses GitHub release tags such as v0.3.0.
    /// </summary>
    public static bool TryParseVersion(string? tagName, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return false;
        }

        var normalized = tagName.Trim();
        if (normalized.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[1..];
        }

        var suffixIndex = normalized.IndexOf('-');
        if (suffixIndex >= 0)
        {
            normalized = normalized[..suffixIndex];
        }

        var parts = normalized.Split('.');
        if (parts.Length < 2)
        {
            return false;
        }

        var major = parts.Length > 0 && int.TryParse(parts[0], out var parsedMajor) ? parsedMajor : 0;
        var minor = parts.Length > 1 && int.TryParse(parts[1], out var parsedMinor) ? parsedMinor : 0;
        var patch = parts.Length > 2 && int.TryParse(parts[2], out var parsedPatch) ? parsedPatch : 0;
        version = new Version(major, minor, patch);
        return major > 0 || minor > 0 || patch > 0;
    }

    /// <summary>
    /// Downloads the installer to the temporary folder and verifies its size.
    /// </summary>
    public async Task<string> DownloadInstallerAsync(
        ReleaseUpdate update,
        IProgress<long>? downloadedBytes,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(
            update.InstallerAsset.DownloadUrl,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "AstroDashboard",
            "Updates");
        Directory.CreateDirectory(tempDirectory);

        var tempPath = Path.Combine(tempDirectory, update.InstallerAsset.Name);
        await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var fileStream = new FileStream(
            tempPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None);

        var buffer = new byte[1024 * 1024];
        long totalDownloaded = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytesRead = await responseStream.ReadAsync(buffer, cancellationToken);
            if (bytesRead == 0)
            {
                break;
            }

            await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            totalDownloaded += bytesRead;
            downloadedBytes?.Report(totalDownloaded);
        }

        await fileStream.FlushAsync(cancellationToken);
        fileStream.Close();

        var fileInfo = new FileInfo(tempPath);
        if (fileInfo.Length == 0)
        {
            throw new IOException("The downloaded installer is empty.");
        }

        if (update.InstallerAsset.Size > 0 &&
            fileInfo.Length != update.InstallerAsset.Size)
        {
            throw new IOException(
                $"Downloaded installer size mismatch. Expected {update.InstallerAsset.Size} bytes, got {fileInfo.Length} bytes.");
        }

        return tempPath;
    }

    /// <summary>
    /// Launches the downloaded installer and closes AstroDashboard.
    /// </summary>
    public void LaunchInstallerAndExit(string installerPath)
    {
        if (!File.Exists(installerPath))
        {
            throw new FileNotFoundException("The downloaded installer could not be found.", installerPath);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = installerPath,
            UseShellExecute = true,
            Arguments = "/CLOSEAPPLICATIONS /NORESTART"
        };
        Process.Start(startInfo);

        System.Windows.Application.Current.Shutdown();
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [JsonPropertyName("assets")]
        public GitHubAsset[] Assets { get; set; } = [];
    }

    private sealed class GitHubAsset
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("digest")]
        public string? Digest { get; set; }
    }
}
