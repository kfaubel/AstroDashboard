using AstroDashboard.Models;
using System.Globalization;
using System.Text.RegularExpressions;
using System.IO;

namespace AstroDashboard.Services;

public class DirectoryScanner
{
    private const string DataFolderName = "Data";
    private static readonly string[] FrameFolderNames = ["LIGHT", "DARK", "BIAS", "FLAT"];
    private static readonly Regex NightFolderPattern = new(@"^NIGHT_\d{4}-\d{2}-\d{2}$");
    private static readonly Regex FitsFilePattern = new(@"^(\d{4}-\d{2}-\d{2})_\d{2}-\d{2}-\d{2}_(.*?)_.+?_(\d+(?:\.\d+)?)s(?:_|\.)", RegexOptions.IgnoreCase);
    private static readonly Regex RmsPattern = new(@"(?:^|_)RMS_(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
    private static readonly Regex HfrPattern = new(@"(?:^|_)HFR_(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
    
    public class ProjectData
    {
        public string StorageName { get; set; } = string.Empty;
        public string StoragePath { get; set; } = string.Empty;
        public string TelescopeName { get; set; } = string.Empty;
        public string ProjectName { get; set; } = string.Empty;
        public string ProjectFolderPath { get; set; } = string.Empty;
        public bool HasVisibleSiblingFoldersBesidesData { get; set; }
        public long ProjectSizeBytes { get; set; }
        public Dictionary<string, long> NightSizeBytes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<string>> NightFrameFolders { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
        public List<AstronomyData> Files { get; set; } = new();
    }

    public List<ProjectData> ScanDirectory(string rootPath)
    {
        var results = new List<ProjectData>();
        
        if (!Directory.Exists(rootPath))
        {
            throw new DirectoryNotFoundException($"Root directory not found: {rootPath}");
        }

        ScanDirectoryRecursive(rootPath, rootPath, results);
        return results;
    }

    /// <summary>
    /// Finds storage/telescope/project structure without reading file metrics or folder sizes.
    /// </summary>
    public List<ProjectData> ScanDirectoryStructure(string rootPath)
    {
        var results = new List<ProjectData>();

        if (!Directory.Exists(rootPath))
        {
            throw new DirectoryNotFoundException($"Root directory not found: {rootPath}");
        }

        ScanDirectoryStructureRecursive(rootPath, rootPath, results);
        return results;
    }

    /// <summary>
    /// Reads FITS metrics and folder sizes for one project discovered by ScanDirectoryStructure.
    /// </summary>
    public ProjectData ScanProjectDetails(ProjectData project)
    {
        if (string.IsNullOrWhiteSpace(project.ProjectFolderPath))
        {
            return project;
        }

        var dataPath = Path.Combine(project.ProjectFolderPath, "Data");
        if (!Directory.Exists(dataPath))
        {
            return project;
        }

        project.ProjectSizeBytes = GetDirectorySize(project.ProjectFolderPath);
        project.NightSizeBytes = GetNightSizeMap(project.ProjectFolderPath);
        project.NightFrameFolders = GetNightFrameMap(project.ProjectFolderPath);
        project.Files = ScanDataFolder(dataPath);
        return project;
    }

    private void ScanDirectoryStructureRecursive(string rootPath, string currentPath, List<ProjectData> results)
    {
        try
        {
            foreach (var dir in Directory.GetDirectories(currentPath))
            {
                var dirName = Path.GetFileName(dir);
                if (dirName == DataFolderName)
                {
                    var projectPath = Path.GetDirectoryName(dir)!;
                    var pathParts = GetPathParts(rootPath, projectPath);
                    results.Add(new ProjectData
                    {
                        StorageName = Path.GetFileName(Path.TrimEndingDirectorySeparator(rootPath)),
                        StoragePath = rootPath,
                        TelescopeName = pathParts.Item1,
                        ProjectName = pathParts.Item2,
                        ProjectFolderPath = projectPath,
                        HasVisibleSiblingFoldersBesidesData = HasVisibleSiblingFoldersBesidesData(projectPath),
                        Files = new List<AstronomyData>()
                    });
                }
                else
                {
                    ScanDirectoryStructureRecursive(rootPath, dir, results);
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void ScanDirectoryRecursive(string rootPath, string currentPath, List<ProjectData> results)
    {
        try
        {
            var directories = Directory.GetDirectories(currentPath);
            
            foreach (var dir in directories)
            {
                var dirName = Path.GetFileName(dir);
                
                if (dirName == DataFolderName)
                {
                    // Found a Data folder - extract telescope and project names
                    var projectPath = Path.GetDirectoryName(dir)!;
                    var pathParts = GetPathParts(rootPath, projectPath);
                    
                    var projectData = new ProjectData
                    {
                        StorageName = Path.GetFileName(Path.TrimEndingDirectorySeparator(rootPath)),
                        StoragePath = rootPath,
                        TelescopeName = pathParts.Item1,
                        ProjectName = pathParts.Item2,
                        ProjectFolderPath = projectPath,
                        HasVisibleSiblingFoldersBesidesData = HasVisibleSiblingFoldersBesidesData(projectPath),
                        ProjectSizeBytes = GetDirectorySize(projectPath),
                        NightSizeBytes = GetNightSizeMap(projectPath),
                        NightFrameFolders = GetNightFrameMap(projectPath),
                        Files = ScanDataFolder(dir)
                    };

                    // Keep the project even if it currently has no parsable files so folder visibility is complete.
                    results.Add(projectData);
                }
                else
                {
                    // Recurse into subdirectories
                    ScanDirectoryRecursive(rootPath, dir, results);
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Skip directories we don't have permission to access
        }
    }

    private (string telescope, string project) GetPathParts(string rootPath, string projectPath)
    {
        var relativePath = Path.GetRelativePath(rootPath, projectPath);
        var parts = relativePath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        
        if (parts.Length == 0)
        {
            return ("Unknown", "Unknown");
        }
        else if (parts.Length == 1)
        {
            return (parts[0], "Default");
        }
        else
        {
            var telescopeName = string.Join(" - ", parts.Take(parts.Length - 1));
            return (telescopeName, parts[^1]);
        }
    }

    private List<AstronomyData> ScanDataFolder(string dataPath)
    {
        var results = new List<AstronomyData>();
        
        try
        {
            var nightDirs = Directory.GetDirectories(dataPath);
            
            foreach (var nightDir in nightDirs)
            {
                var nightName = Path.GetFileName(nightDir);
                
                if (!NightFolderPattern.IsMatch(nightName))
                {
                    continue;
                }
                
                foreach (var frameFolderName in FrameFolderNames)
                {
                    var frameDir = Path.Combine(nightDir, frameFolderName);
                    if (!Directory.Exists(frameDir))
                    {
                        continue;
                    }

                    try
                    {
                        var fitsFiles = Directory.GetFiles(frameDir, "*.fits");

                        foreach (var fitsFile in fitsFiles)
                        {
                            var fileName = Path.GetFileName(fitsFile);
                            var parsed = ParseFitsFileName(fileName, nightDir, frameFolderName);

                            if (parsed != null)
                            {
                                results.Add(parsed);
                            }
                        }
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // Skip frame folders that cannot be accessed.
                    }
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Skip if we can't access the Data folder
        }
        
        return results;
    }

    private AstronomyData? ParseFitsFileName(
        string fileName,
        string nightFolderPath,
        string frameFolderName)
    {
        var match = FitsFilePattern.Match(fileName);
        
        if (!match.Success)
        {
            return null;
        }
        
        if (!DateTime.TryParse(match.Groups[1].Value, out var date))
        {
            return null;
        }

        if (!TryParseFilter(match.Groups[2].Value, out var filter))
        {
            return null;
        }

        if (!double.TryParse(match.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var exposure))
        {
            return null;
        }

        if (!TryParseMetricAfterToken(fileName, RmsPattern, out var rms))
        {
            return null;
        }

        if (!TryParseMetricAfterToken(fileName, HfrPattern, out var hfr))
        {
            return null;
        }
        
        return new AstronomyData
        {
            FileName = fileName,
            NightFolderPath = nightFolderPath,
            FrameFolderName = frameFolderName,
            Date = date,
            Filter = filter,
            ExposureSeconds = exposure,
            Rms = rms,
            Hfr = hfr
        };
    }

    private static bool TryParseMetricAfterToken(string fileName, Regex pattern, out double value)
    {
        value = 0;
        var metricMatch = pattern.Match(fileName);
        if (!metricMatch.Success)
        {
            return false;
        }

        return double.TryParse(metricMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseFilter(string token, out char filter)
    {
        filter = default;
        var normalized = token.Trim();

        if (string.IsNullOrEmpty(normalized))
        {
            return false;
        }

        if (normalized.Length == 1)
        {
            var single = char.ToUpperInvariant(normalized[0]);
            if (single is 'L' or 'R' or 'G' or 'B' or 'S' or 'H' or 'O')
            {
                filter = single;
                return true;
            }
        }

        switch (normalized.ToUpperInvariant())
        {
            case "RED":
                filter = 'R';
                return true;
            case "GREEN":
                filter = 'G';
                return true;
            case "BLUE":
                filter = 'B';
                return true;
            case "LUMINANCE":
            case "LUM":
                filter = 'L';
                return true;
            case "SII":
            case "S2":
                filter = 'S';
                return true;
            case "HA":
            case "HALPHA":
            case "HYDROGEN":
                filter = 'H';
                return true;
            case "OIII":
            case "O3":
                filter = 'O';
                return true;
            default:
                return false;
        }
    }

    private static bool HasVisibleSiblingFoldersBesidesData(string projectPath)
    {
        try
        {
            var childDirectories = Directory.GetDirectories(projectPath);

            foreach (var childDirectory in childDirectories)
            {
                var name = Path.GetFileName(childDirectory);
                if (string.Equals(name, DataFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    var attributes = File.GetAttributes(childDirectory);
                    var isHiddenOrSystem = attributes.HasFlag(FileAttributes.Hidden) || attributes.HasFlag(FileAttributes.System);
                    if (isHiddenOrSystem)
                    {
                        continue;
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }
                catch (IOException)
                {
                    continue;
                }

                return true;
            }
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }

        return false;
    }

    private static long GetDirectorySize(string directoryPath)
    {
        long size = 0;

        try
        {
            foreach (var filePath in Directory.EnumerateFiles(directoryPath, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var attributes = File.GetAttributes(filePath);
                    if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        continue;
                    }

                    size += new FileInfo(filePath).Length;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return size;
    }

    private static Dictionary<string, long> GetNightSizeMap(string projectPath)
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var dataPath = Path.Combine(projectPath, "Data");

        if (!Directory.Exists(dataPath))
        {
            return result;
        }

        try
        {
            foreach (var nightPath in Directory.EnumerateDirectories(dataPath))
            {
                var nightName = Path.GetFileName(nightPath);
                if (NightFolderPattern.IsMatch(nightName))
                {
                    result[nightPath] = GetDirectorySize(nightPath);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return result;
    }

    private static Dictionary<string, List<string>> GetNightFrameMap(string projectPath)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var dataPath = Path.Combine(projectPath, "Data");

        if (!Directory.Exists(dataPath))
        {
            return result;
        }

        try
        {
            foreach (var nightPath in Directory.EnumerateDirectories(dataPath))
            {
                var nightName = Path.GetFileName(nightPath);
                if (!NightFolderPattern.IsMatch(nightName))
                {
                    continue;
                }

                var frameFolders = FrameFolderNames
                    .Where(frameFolderName =>
                        Directory.Exists(Path.Combine(nightPath, frameFolderName)))
                    .ToList();

                if (frameFolders.Count > 0)
                {
                    result[nightPath] = frameFolders;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return result;
    }
}
