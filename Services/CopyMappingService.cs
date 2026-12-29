using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;

namespace AstroDashboard.Services;

/// <summary>
/// Defines a source capture root and the destination project root for an Update mapping.
/// </summary>
public sealed class DirectoryMapping
{
    public string SourceRoot { get; set; } = string.Empty;
    public string DestinationRoot { get; set; } = string.Empty;
}

/// <summary>
/// Reports Update progress to the UI.
/// </summary>
public sealed record CopyProgressReport(
    string TargetName,
    int CompletedFiles,
    int TotalFiles,
    int CompletedFolders,
    int TotalFolders,
    int CopiedFolders,
    int SkippedFolders,
    int ErrorCount,
    TimeSpan Elapsed,
    string Status,
    string CurrentFile);

/// <summary>
/// Summarizes a completed Update operation.
/// </summary>
public sealed record CopyUpdateResult(
    int CopiedFolders,
    int SkippedFolders,
    int ErrorCount,
    IReadOnlyList<string> Errors,
    bool WasCancelled);

/// <summary>
/// Contains preview text and aggregate counts for an Update run.
/// </summary>
public sealed record CopyPreview(
    IReadOnlyList<CopyPreviewItem> Items,
    IReadOnlyList<string> Lines,
    int TotalFoldersToCopy,
    int TotalFilesToCopy,
    long TotalBytesToCopy,
    bool HasUnknownMeasurements,
    int SkippedFolders);

/// <summary>
/// Describes one row in the Update preview list.
/// </summary>
public sealed record CopyPreviewItem(
    CopyCandidate Candidate,
    int? FileCount,
    long? TotalBytes,
    bool HasUnknownMeasurement);

/// <summary>
/// Discovers and copies N.I.N.A. capture folders according to configured mappings.
/// </summary>
public sealed class CopyMappingService
{
    private static readonly Regex DateFolderPattern = new(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.CultureInvariant);
    private static readonly Regex NightFolderPattern = new(@"^NIGHT_\d{4}-\d{2}-\d{2}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Builds preview lines and totals for a pending Update.
    /// </summary>
    public CopyPreview BuildPreview(IEnumerable<DirectoryMapping> mappings, CancellationToken cancellationToken)
    {
        var candidates = BuildCopyPlan(mappings).ToList();
        var items = new List<CopyPreviewItem>(candidates.Count);
        var rows = new List<(string Files, string Source, string Destination)>(candidates.Count);
        var totalFiles = 0;
        long totalBytes = 0;
        var hasUnknownMeasurements = false;

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var measurement = SafeMeasureCopyableFiles(candidate.SourceFolder, cancellationToken);
            totalFiles += measurement.FileCount > 0 ? measurement.FileCount : 0;
            totalBytes += measurement.TotalBytes > 0 ? measurement.TotalBytes : 0;
            hasUnknownMeasurements = hasUnknownMeasurements || !measurement.IsComplete;
            items.Add(new CopyPreviewItem(
                candidate,
                measurement.FileCount >= 0 ? measurement.FileCount : null,
                measurement.TotalBytes >= 0 ? measurement.TotalBytes : null,
                !measurement.IsComplete));
            rows.Add((
                measurement.FileCount >= 0 ? measurement.FileCount.ToString(CultureInfo.InvariantCulture) : "?",
                candidate.SourceSummary,
                candidate.DestinationSummary));
        }

        var lines = BuildPreviewTable(rows);

        return new CopyPreview(
            items,
            lines,
            candidates.Count,
            totalFiles,
            totalBytes,
            hasUnknownMeasurements,
            CountSkippedFolders(mappings));
    }

    public CopyUpdateResult Update(
        IEnumerable<DirectoryMapping> mappings,
        IProgress<CopyProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        var candidates = BuildCopyPlan(mappings).ToList();
        return UpdateCandidates(candidates, CountSkippedFolders(mappings), progress, cancellationToken);
    }

    /// <summary>
    /// Copies only the provided candidates and reports progress.
    /// </summary>
    public CopyUpdateResult UpdateCandidates(
        IEnumerable<CopyCandidate> candidatesToCopy,
        int skippedFolders,
        IProgress<CopyProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        var candidates = candidatesToCopy.ToList();
        var totalFolders = candidates.Count;
        var candidateMeasurements = new Dictionary<CopyCandidate, (int FileCount, long TotalBytes, bool IsComplete)>();
        var totalFiles = 0;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var measurement = SafeMeasureCopyableFiles(candidate.SourceFolder, cancellationToken);
            candidateMeasurements[candidate] = measurement;
            totalFiles += Math.Max(0, measurement.FileCount);
        }

        var copiedFolders = 0;
        var completedFolders = 0;
        var completedFiles = 0;
        var errors = new List<string>();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var wasCancelled = false;

        foreach (var candidate in candidates)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                wasCancelled = true;
                break;
            }

            var measurement = candidateMeasurements[candidate];
            var fileCount = measurement.FileCount;

            progress?.Report(new CopyProgressReport(
                candidate.TargetName,
                completedFiles,
                totalFiles,
                completedFolders,
                totalFolders,
                copiedFolders,
                skippedFolders,
                errors.Count,
                stopwatch.Elapsed,
                fileCount >= 0
                    ? $"Copying {fileCount} files from {candidate.SourceSummary} to {candidate.DestinationSummary}"
                    : $"Copying files from {candidate.SourceSummary} to {candidate.DestinationSummary}",
                string.Empty));

            try
            {
                CopyFolderAtomically(
                    candidate.SourceFolder,
                    candidate.DestinationFolder,
                    sourceFile =>
                    {
                        completedFiles++;
                        progress?.Report(new CopyProgressReport(
                            candidate.TargetName,
                            completedFiles,
                            totalFiles,
                            completedFolders,
                            totalFolders,
                            copiedFolders,
                            skippedFolders,
                            errors.Count,
                            stopwatch.Elapsed,
                            $"Copying file {Math.Max(1, completedFiles)} of {Math.Max(1, totalFiles)}",
                            sourceFile));
                    },
                    cancellationToken);
                copiedFolders++;
            }
            catch (OperationCanceledException)
            {
                wasCancelled = true;
                break;
            }
            catch (Exception ex)
            {
                errors.Add($"{candidate.TargetName}: {ex.Message}");
            }
            finally
            {
                completedFolders++;
            }

            progress?.Report(new CopyProgressReport(
                candidate.TargetName,
                completedFiles,
                totalFiles,
                completedFolders,
                totalFolders,
                copiedFolders,
                skippedFolders,
                errors.Count,
                stopwatch.Elapsed,
                completedFolders == totalFolders
                    ? "Update complete"
                    : $"Completed {completedFolders} of {totalFolders} folders",
                string.Empty));
        }

        return new CopyUpdateResult(
            copiedFolders,
            skippedFolders,
            errors.Count,
            errors,
            wasCancelled);
    }

    /// <summary>
    /// Finds destination-absent LIGHT, DARK, BIAS, and FLAT folders under all configured mappings.
    /// </summary>
    public IReadOnlyList<CopyCandidate> BuildCopyPlan(IEnumerable<DirectoryMapping> mappings)
    {
        var candidates = new List<CopyCandidate>();

        foreach (var mapping in mappings)
        {
            if (string.IsNullOrWhiteSpace(mapping.SourceRoot) ||
                string.IsNullOrWhiteSpace(mapping.DestinationRoot) ||
                !Directory.Exists(mapping.SourceRoot))
            {
                continue;
            }

            foreach (var dateFolder in Directory.GetDirectories(mapping.SourceRoot))
            {
                var dateName = Path.GetFileName(dateFolder);
                if (!DateFolderPattern.IsMatch(dateName) ||
                    !DateTime.TryParseExact(dateName, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out _))
                {
                    continue;
                }

                foreach (var targetFolder in Directory.GetDirectories(dateFolder))
                {
                    var targetName = Path.GetFileName(targetFolder);
                    if (string.IsNullOrWhiteSpace(targetName))
                    {
                        continue;
                    }

                    var dataFolder = Path.Combine(targetFolder, "Data");
                    if (!Directory.Exists(dataFolder))
                    {
                        continue;
                    }

                    foreach (var nightFolder in Directory.GetDirectories(dataFolder))
                    {
                        var nightName = Path.GetFileName(nightFolder);
                        if (!NightFolderPattern.IsMatch(nightName))
                        {
                            continue;
                        }

                        foreach (var typeFolder in Directory.GetDirectories(nightFolder))
                        {
                            var typeName = Path.GetFileName(typeFolder);
                            if (!IsSupportedFrameFolder(typeName))
                            {
                                continue;
                            }

                            var destinationFolder = Path.Combine(
                                mapping.DestinationRoot,
                                targetName,
                                "Data",
                                nightName,
                                typeName);

                            if (Directory.Exists(destinationFolder))
                            {
                                continue;
                            }

                            candidates.Add(new CopyCandidate(
                                targetName,
                                nightName,
                                typeName,
                                BuildSourceSummary(mapping.SourceRoot, dateName, targetName),
                                BuildDestinationSummary(mapping.DestinationRoot, targetName, nightName),
                                typeFolder,
                                destinationFolder));
                        }
                    }
                }
            }
        }

        return candidates
            .DistinctBy(candidate => candidate.DestinationFolder, StringComparer.OrdinalIgnoreCase)
            .OrderBy(candidate => candidate.TargetName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(candidate => candidate.NightName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(candidate => candidate.TypeName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsSupportedFrameFolder(string folderName)
    {
        return string.Equals(folderName, "LIGHT", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(folderName, "DARK", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(folderName, "BIAS", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(folderName, "FLAT", StringComparison.OrdinalIgnoreCase);
    }

    private static int CountSkippedFolders(IEnumerable<DirectoryMapping> mappings)
    {
        var skippedFolders = 0;

        foreach (var mapping in mappings)
        {
            if (string.IsNullOrWhiteSpace(mapping.SourceRoot) ||
                string.IsNullOrWhiteSpace(mapping.DestinationRoot) ||
                !Directory.Exists(mapping.SourceRoot))
            {
                continue;
            }

            foreach (var dateFolder in Directory.GetDirectories(mapping.SourceRoot))
            {
                var dateName = Path.GetFileName(dateFolder);
                if (!DateFolderPattern.IsMatch(dateName) ||
                    !DateTime.TryParseExact(dateName, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out _))
                {
                    continue;
                }

                foreach (var targetFolder in Directory.GetDirectories(dateFolder))
                {
                    var targetName = Path.GetFileName(targetFolder);
                    var dataFolder = Path.Combine(targetFolder, "Data");
                    if (string.IsNullOrWhiteSpace(targetName) || !Directory.Exists(dataFolder))
                    {
                        continue;
                    }

                    foreach (var nightFolder in Directory.GetDirectories(dataFolder))
                    {
                        var nightName = Path.GetFileName(nightFolder);
                        if (!NightFolderPattern.IsMatch(nightName))
                        {
                            continue;
                        }

                        foreach (var typeFolder in Directory.GetDirectories(nightFolder))
                        {
                            var typeName = Path.GetFileName(typeFolder);
                            if (!IsSupportedFrameFolder(typeName))
                            {
                                continue;
                            }

                            var destinationFolder = Path.Combine(
                                mapping.DestinationRoot,
                                targetName,
                                "Data",
                                nightName,
                                typeName);

                            if (Directory.Exists(destinationFolder))
                            {
                                skippedFolders++;
                            }
                        }
                    }
                }
            }
        }

        return skippedFolders;
    }

    private static void CopyFolderAtomically(
        string sourceFolder,
        string destinationFolder,
        Action<string> onFileCopied,
        CancellationToken cancellationToken)
    {
        var destinationParent = Path.GetDirectoryName(destinationFolder);
        if (string.IsNullOrWhiteSpace(destinationParent))
        {
            throw new IOException($"Cannot determine destination parent for '{destinationFolder}'.");
        }

        Directory.CreateDirectory(destinationParent);
        var temporaryFolder = Path.Combine(destinationParent, $".AstroDashboard-{Guid.NewGuid():N}.tmp");

        try
        {
            Directory.CreateDirectory(temporaryFolder);
            CopyDirectoryContents(sourceFolder, temporaryFolder, onFileCopied, cancellationToken);
            Directory.Move(temporaryFolder, destinationFolder);
        }
        catch
        {
            if (Directory.Exists(temporaryFolder))
            {
                Directory.Delete(temporaryFolder, true);
            }
            throw;
        }
    }

    private static void CopyDirectoryContents(
        string sourceDirectory,
        string destinationDirectory,
        Action<string> onFileCopied,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destinationDirectory);

        foreach (var sourceFile in Directory.GetFiles(sourceDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var attributes = File.GetAttributes(sourceFile);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            var destinationFile = Path.Combine(destinationDirectory, Path.GetFileName(sourceFile));
            File.Copy(sourceFile, destinationFile, false);
            onFileCopied(sourceFile);
        }

        foreach (var sourceSubdirectory in Directory.GetDirectories(sourceDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var attributes = File.GetAttributes(sourceSubdirectory);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            var destinationSubdirectory = Path.Combine(destinationDirectory, Path.GetFileName(sourceSubdirectory));
            CopyDirectoryContents(sourceSubdirectory, destinationSubdirectory, onFileCopied, cancellationToken);
        }
    }

    private static (int FileCount, long TotalBytes, bool IsComplete) MeasureCopyableFiles(string sourceDirectory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var count = 0;
        long totalBytes = 0;

        foreach (var sourceFile in Directory.GetFiles(sourceDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(sourceFile);
            if (!attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                count++;
                totalBytes += new FileInfo(sourceFile).Length;
            }
        }

        foreach (var sourceSubdirectory in Directory.GetDirectories(sourceDirectory))
        {
            var attributes = File.GetAttributes(sourceSubdirectory);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            var nested = MeasureCopyableFiles(sourceSubdirectory, cancellationToken);
            count += nested.FileCount;
            totalBytes += nested.TotalBytes;
        }

        return (count, totalBytes, true);
    }

    private static (int FileCount, long TotalBytes, bool IsComplete) SafeMeasureCopyableFiles(string sourceDirectory, CancellationToken cancellationToken)
    {
        try
        {
            return MeasureCopyableFiles(sourceDirectory, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            return (-1, -1, false);
        }
        catch (IOException)
        {
            return (-1, -1, false);
        }
    }

    private static string BuildSourceSummary(string sourceRoot, string dateName, string targetName)
    {
        return $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(sourceRoot))}\\{dateName}\\{targetName}";
    }

    private static string BuildDestinationSummary(string destinationRoot, string targetName, string nightName)
    {
        return $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(destinationRoot))}\\{targetName}\\Data\\{nightName}";
    }

    private static IReadOnlyList<string> BuildPreviewTable(
        IReadOnlyList<(string Files, string Source, string Destination)> rows)
    {
        const string filesHeader = "Files";
        const string sourceHeader = "Source";
        const string destinationHeader = "Destination";

        var filesWidth = Math.Max(filesHeader.Length, rows.Count == 0 ? 0 : rows.Max(row => row.Files.Length));
        var sourceWidth = Math.Max(sourceHeader.Length, rows.Count == 0 ? 0 : rows.Max(row => row.Source.Length));

        var lines = new List<string>(rows.Count + 2)
        {
            $"{filesHeader.PadRight(filesWidth)} | {sourceHeader.PadRight(sourceWidth)} | {destinationHeader}",
            $"{new string('-', filesWidth)}-+-{new string('-', sourceWidth)}-+-{new string('-', destinationHeader.Length)}"
        };

        foreach (var row in rows)
        {
            lines.Add($"{row.Files.PadLeft(filesWidth)} | {row.Source.PadRight(sourceWidth)} | {row.Destination}");
        }

        return lines;
    }
}

/// <summary>
/// Describes one source type folder that can be copied to the destination.
/// </summary>
public sealed record CopyCandidate(
    string TargetName,
    string NightName,
    string TypeName,
    string SourceSummary,
    string DestinationSummary,
    string SourceFolder,
    string DestinationFolder);
