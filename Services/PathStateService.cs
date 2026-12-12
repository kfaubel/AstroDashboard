using System.IO;
using System.Text.Json;

namespace AstroDashboard.Services;

public class PathStateService
{
    private readonly string _stateFilePath;
    private readonly string _darkModeStateFilePath;
    private readonly string _storageDirectoriesStateFilePath;
    private readonly string _directoryMappingsStateFilePath;
    private readonly string _checkForUpdatesAtStartupStateFilePath;

    public PathStateService()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appFolder = Path.Combine(appData, "AstroDashboard");
        Directory.CreateDirectory(appFolder);
        _stateFilePath = Path.Combine(appFolder, "last-path.txt");
        _darkModeStateFilePath = Path.Combine(appFolder, "dark-mode.txt");
        _storageDirectoriesStateFilePath = Path.Combine(appFolder, "storage-directories.json");
        _directoryMappingsStateFilePath = Path.Combine(appFolder, "directory-mappings.json");
        _checkForUpdatesAtStartupStateFilePath = Path.Combine(appFolder, "check-for-updates-at-startup.txt");
    }

    public string? GetLastPath()
    {
        try
        {
            if (!File.Exists(_stateFilePath))
            {
                return null;
            }

            var path = File.ReadAllText(_stateFilePath).Trim();
            return Directory.Exists(path) ? path : null;
        }
        catch
        {
            return null;
        }
    }

    public void SaveLastPath(string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            {
                File.WriteAllText(_stateFilePath, path);
            }
        }
        catch
        {
            // Ignore state persistence errors.
        }
    }

    public bool? GetDarkModePreference()
    {
        try
        {
            if (!File.Exists(_darkModeStateFilePath))
            {
                return null;
            }

            var value = File.ReadAllText(_darkModeStateFilePath).Trim();
            if (bool.TryParse(value, out var isDarkMode))
            {
                return isDarkMode;
            }
        }
        catch
        {
            // Ignore state persistence errors.
        }

        return null;
    }

    public void SaveDarkModePreference(bool isDarkMode)
    {
        try
        {
            File.WriteAllText(_darkModeStateFilePath, isDarkMode.ToString());
        }
        catch
        {
            // Ignore state persistence errors.
        }
    }

    public IReadOnlyList<string> GetStorageDirectories()
    {
        try
        {
            if (!File.Exists(_storageDirectoriesStateFilePath))
            {
                var lastPath = GetLastPath();
                return string.IsNullOrWhiteSpace(lastPath)
                    ? Array.Empty<string>()
                    : new[] { lastPath };
            }

            var json = File.ReadAllText(_storageDirectoriesStateFilePath);
            var paths = JsonSerializer.Deserialize<string[]>(json);
            return paths?
                .Where(Directory.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray() ?? Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public void SaveStorageDirectories(IEnumerable<string> paths)
    {
        try
        {
            var existingPaths = paths
                .Where(path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            File.WriteAllText(
                _storageDirectoriesStateFilePath,
                JsonSerializer.Serialize(existingPaths));

            if (existingPaths.Length > 0)
            {
                SaveLastPath(existingPaths[0]);
            }
        }
        catch
        {
            // Ignore state persistence errors.
        }
    }

    /// <summary>
    /// Gets persisted source-to-destination directory mappings.
    /// </summary>
    public IReadOnlyList<DirectoryMapping> GetDirectoryMappings()
    {
        try
        {
            if (!File.Exists(_directoryMappingsStateFilePath))
            {
                return Array.Empty<DirectoryMapping>();
            }

            var json = File.ReadAllText(_directoryMappingsStateFilePath);
            var mappings = JsonSerializer.Deserialize<DirectoryMapping[]>(json);
            return mappings?
                .Where(mapping =>
                    !string.IsNullOrWhiteSpace(mapping.SourceRoot) &&
                    !string.IsNullOrWhiteSpace(mapping.DestinationRoot))
                .DistinctBy(mapping =>
                    $"{mapping.SourceRoot}\n{mapping.DestinationRoot}",
                    StringComparer.OrdinalIgnoreCase)
                .ToArray() ?? Array.Empty<DirectoryMapping>();
        }
        catch
        {
            return Array.Empty<DirectoryMapping>();
        }
    }

    /// <summary>
    /// Persists source-to-destination directory mappings.
    /// </summary>
    public void SaveDirectoryMappings(IEnumerable<DirectoryMapping> mappings)
    {
        try
        {
            var existingMappings = mappings
                .Where(mapping =>
                    !string.IsNullOrWhiteSpace(mapping.SourceRoot) &&
                    !string.IsNullOrWhiteSpace(mapping.DestinationRoot))
                .DistinctBy(mapping =>
                    $"{mapping.SourceRoot}\n{mapping.DestinationRoot}",
                    StringComparer.OrdinalIgnoreCase)
                .ToArray();

            File.WriteAllText(
                _directoryMappingsStateFilePath,
                JsonSerializer.Serialize(existingMappings));
        }
        catch
        {
            // Ignore state persistence errors.
        }
    }

    /// <summary>
    /// Gets whether the app should check for AstroDashboard releases at startup.
    /// </summary>
    public bool GetCheckForUpdatesAtStartup()
    {
        try
        {
            if (!File.Exists(_checkForUpdatesAtStartupStateFilePath))
            {
                return true;
            }

            return bool.TryParse(
                File.ReadAllText(_checkForUpdatesAtStartupStateFilePath).Trim(),
                out var enabled)
                && enabled;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// Saves whether the app should check for AstroDashboard releases at startup.
    /// </summary>
    public void SaveCheckForUpdatesAtStartup(bool enabled)
    {
        try
        {
            File.WriteAllText(_checkForUpdatesAtStartupStateFilePath, enabled.ToString());
        }
        catch
        {
            // Ignore state persistence errors.
        }
    }
}
