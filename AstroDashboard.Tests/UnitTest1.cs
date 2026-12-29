using AstroDashboard.Services;
using AstroDashboard.ViewModels;

namespace AstroDashboard.Tests;

public sealed class CopyMappingServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        $"AstroDashboard.Tests-{Guid.NewGuid():N}");

    [Fact]
    public void BuildCopyPlan_FindsSupportedFrameCandidates()
    {
        var sourceRoot = Path.Combine(_tempRoot, "Source");
        var destinationRoot = Path.Combine(_tempRoot, "Destination");
        var targetRoot = Path.Combine(sourceRoot, "2026-11-18", "M 42 - Orion Nebular Panel 2");
        var lightFolder = Path.Combine(targetRoot, "Data", "NIGHT_2026-11-18", "LIGHT");
        var flatFolder = Path.Combine(targetRoot, "Data", "NIGHT_2026-11-18", "FLAT");
        var darkFolder = Path.Combine(targetRoot, "Data", "NIGHT_2026-11-18", "DARK");
        var biasFolder = Path.Combine(targetRoot, "Data", "NIGHT_2026-11-18", "BIAS");
        Directory.CreateDirectory(lightFolder);
        Directory.CreateDirectory(flatFolder);
        Directory.CreateDirectory(darkFolder);
        Directory.CreateDirectory(biasFolder);

        var service = new CopyMappingService();
        var candidates = service.BuildCopyPlan(new[]
        {
            new DirectoryMapping
            {
                SourceRoot = sourceRoot,
                DestinationRoot = destinationRoot
            }
        });

        Assert.Equal(4, candidates.Count);
        Assert.Contains(candidates, candidate =>
            candidate.TargetName == "M 42 - Orion Nebular Panel 2" &&
            candidate.TypeName == "LIGHT");
        Assert.Contains(candidates, candidate =>
            candidate.TargetName == "M 42 - Orion Nebular Panel 2" &&
            candidate.TypeName == "FLAT");
        Assert.Contains(candidates, candidate =>
            candidate.TargetName == "M 42 - Orion Nebular Panel 2" &&
            candidate.TypeName == "DARK");
        Assert.Contains(candidates, candidate =>
            candidate.TargetName == "M 42 - Orion Nebular Panel 2" &&
            candidate.TypeName == "BIAS");
    }

    [Fact]
    public void Update_CopiesNestedContentsAndSkipsDestinationOnSecondRun()
    {
        var sourceRoot = Path.Combine(_tempRoot, "Source");
        var destinationRoot = Path.Combine(_tempRoot, "Destination");
        var targetRoot = Path.Combine(sourceRoot, "2026-11-18", "M 42 - Orion Nebular Panel 2");
        var lightFolder = Path.Combine(targetRoot, "Data", "NIGHT_2026-11-18", "LIGHT");
        var nestedFolder = Path.Combine(lightFolder, "Calibrated");
        Directory.CreateDirectory(nestedFolder);
        File.WriteAllText(Path.Combine(lightFolder, "capture.fits"), "test");
        File.WriteAllText(Path.Combine(nestedFolder, "capture.csv"), "test");

        var mapping = new DirectoryMapping
        {
            SourceRoot = sourceRoot,
            DestinationRoot = destinationRoot
        };
        var service = new CopyMappingService();

        var firstResult = service.Update(
            new[] { mapping },
            progress: null,
            CancellationToken.None);

        Assert.False(firstResult.WasCancelled);
        Assert.Equal(1, firstResult.CopiedFolders);
        Assert.Equal(0, firstResult.SkippedFolders);
        Assert.Equal(0, firstResult.ErrorCount);

        var destinationLightFolder = Path.Combine(
            destinationRoot,
            "M 42 - Orion Nebular Panel 2",
            "Data",
            "NIGHT_2026-11-18",
            "LIGHT");
        Assert.True(File.Exists(Path.Combine(destinationLightFolder, "capture.fits")));
        Assert.True(File.Exists(Path.Combine(destinationLightFolder, "Calibrated", "capture.csv")));

        var secondResult = service.Update(
            new[] { mapping },
            progress: null,
            CancellationToken.None);

        Assert.Equal(0, secondResult.CopiedFolders);
        Assert.Equal(1, secondResult.SkippedFolders);
    }

    [Fact]
    public void BuildCopyPlan_IgnoresInvalidDateAndNightFolders()
    {
        var sourceRoot = Path.Combine(_tempRoot, "Source");
        var destinationRoot = Path.Combine(_tempRoot, "Destination");
        var invalidDateTarget = Path.Combine(sourceRoot, "not-a-date", "Target");
        Directory.CreateDirectory(Path.Combine(invalidDateTarget, "Data", "NIGHT_2026-11-18", "LIGHT"));
        var invalidNight = Path.Combine(sourceRoot, "2026-11-18", "Target", "Data", "wrong-night");
        Directory.CreateDirectory(Path.Combine(invalidNight, "LIGHT"));

        var candidates = new CopyMappingService().BuildCopyPlan(new[]
        {
            new DirectoryMapping
            {
                SourceRoot = sourceRoot,
                DestinationRoot = destinationRoot
            }
        });

        Assert.Empty(candidates);
    }

    [Fact]
    public void BuildPreview_IncludesFileCountAndPathSummaries()
    {
        var sourceRoot = Path.Combine(_tempRoot, "TaurusCapture");
        var destinationRoot = Path.Combine(_tempRoot, "Taurus");
        var lightFolder = Path.Combine(
            sourceRoot,
            "2026-11-18",
            "M 42 - Orion Nebular Panel 2",
            "Data",
            "NIGHT_2026-11-18",
            "LIGHT");
        Directory.CreateDirectory(lightFolder);
        File.WriteAllText(Path.Combine(lightFolder, "a.fits"), "x");
        File.WriteAllText(Path.Combine(lightFolder, "b.csv"), "x");

        var preview = new CopyMappingService().BuildPreview(
            new[]
            {
                new DirectoryMapping
                {
                    SourceRoot = sourceRoot,
                    DestinationRoot = destinationRoot
                }
            },
            CancellationToken.None);

        Assert.Equal(1, preview.TotalFoldersToCopy);
        Assert.Equal(2, preview.TotalFilesToCopy);
        Assert.False(preview.HasUnknownMeasurements);
        Assert.True(preview.TotalBytesToCopy > 0);
        Assert.True(preview.Lines.Count >= 3);
        Assert.StartsWith("Files", preview.Lines[0]);
        Assert.Contains(" | Source", preview.Lines[0]);
        Assert.Contains(" | Destination", preview.Lines[0]);
        Assert.Contains("TaurusCapture\\2026-11-18\\M 42 - Orion Nebular Panel 2 | Taurus\\M 42 - Orion Nebular Panel 2\\Data\\NIGHT_2026-11-18", preview.Lines[2]);
    }

    [Fact]
    public void UpdateCandidates_ReportsFileLevelProgressAndCurrentFile()
    {
        var sourceRoot = Path.Combine(_tempRoot, "TaurusCapture");
        var destinationRoot = Path.Combine(_tempRoot, "Taurus");
        var lightFolder = Path.Combine(
            sourceRoot,
            "2026-11-18",
            "M 42 - Orion Nebular Panel 2",
            "Data",
            "NIGHT_2026-11-18",
            "LIGHT");
        Directory.CreateDirectory(lightFolder);
        File.WriteAllText(Path.Combine(lightFolder, "a.fits"), "x");
        File.WriteAllText(Path.Combine(lightFolder, "b.csv"), "x");

        var service = new CopyMappingService();
        var candidate = service.BuildCopyPlan(new[]
        {
            new DirectoryMapping
            {
                SourceRoot = sourceRoot,
                DestinationRoot = destinationRoot
            }
        }).Single();

        var reports = new List<CopyProgressReport>();
        var progress = new Progress<CopyProgressReport>(report => reports.Add(report));

        var result = service.UpdateCandidates(
            new[] { candidate },
            skippedFolders: 0,
            progress,
            CancellationToken.None);

        Assert.False(result.WasCancelled);
        Assert.NotEmpty(reports);
        Assert.Contains(reports, report => report.CompletedFiles == 1 && !string.IsNullOrWhiteSpace(report.CurrentFile));
        Assert.Contains(reports, report => report.CompletedFiles == 2 && report.TotalFiles == 2);
    }

    [Fact]
    public void ScanDirectory_IncludesProjectFolderSize()
    {
        var sourceRoot = Path.Combine(_tempRoot, "Source");
        var projectRoot = Path.Combine(sourceRoot, "Telescope", "Project");
        var dataRoot = Path.Combine(projectRoot, "Data");
        Directory.CreateDirectory(dataRoot);
        File.WriteAllBytes(Path.Combine(projectRoot, "preview.bin"), new byte[1024]);
        File.WriteAllBytes(Path.Combine(dataRoot, "capture.bin"), new byte[2048]);

        var projects = new DirectoryScanner().ScanDirectory(sourceRoot);
        var project = Assert.Single(projects);

        Assert.Equal(3072, project.ProjectSizeBytes);
    }

    [Fact]
    public void ScanDirectory_IncludesNightFolderSize()
    {
        var sourceRoot = Path.Combine(_tempRoot, "Source");
        var nightRoot = Path.Combine(
            sourceRoot,
            "Telescope",
            "Project",
            "Data",
            "NIGHT_2026-11-18");
        Directory.CreateDirectory(nightRoot);
        File.WriteAllBytes(Path.Combine(nightRoot, "capture.bin"), new byte[4096]);
        var nightFolder = Path.GetDirectoryName(nightRoot)!;

        var projects = new DirectoryScanner().ScanDirectory(sourceRoot);
        var project = Assert.Single(projects);

        Assert.True(project.NightSizeBytes.TryGetValue(nightRoot, out var nightSize));
        Assert.Equal(4096, nightSize);
    }

    [Fact]
    public void ScanDirectoryStructure_ReturnsProjectRowsWithoutDetails()
    {
        var sourceRoot = Path.Combine(_tempRoot, "Source");
        var projectRoot = Path.Combine(sourceRoot, "Telescope", "Project");
        var nightRoot = Path.Combine(projectRoot, "Data", "NIGHT_2026-11-18", "LIGHT");
        Directory.CreateDirectory(nightRoot);
        File.WriteAllBytes(Path.Combine(nightRoot, "capture.bin"), new byte[4096]);

        var projects = new DirectoryScanner().ScanDirectoryStructure(sourceRoot);
        var project = Assert.Single(projects);

        Assert.Equal("Telescope", project.TelescopeName);
        Assert.Equal("Project", project.ProjectName);
        Assert.Empty(project.Files);
        Assert.Equal(0, project.ProjectSizeBytes);
    }

    [Fact]
    public void ScanProjectDetails_AddsMetricsAndSizeWithoutChangingProjectIdentity()
    {
        var sourceRoot = Path.Combine(_tempRoot, "Source");
        var projectRoot = Path.Combine(sourceRoot, "Telescope", "Project");
        var nightRoot = Path.Combine(projectRoot, "Data", "NIGHT_2026-11-18", "LIGHT");
        Directory.CreateDirectory(nightRoot);
        File.WriteAllBytes(Path.Combine(nightRoot, "capture.bin"), new byte[4096]);
        var nightFolder = Path.GetDirectoryName(nightRoot)!;

        var scanner = new DirectoryScanner();
        var skeleton = Assert.Single(scanner.ScanDirectoryStructure(sourceRoot));
        var detailed = scanner.ScanProjectDetails(skeleton);

        Assert.Equal("Telescope", detailed.TelescopeName);
        Assert.Equal("Project", detailed.ProjectName);
        Assert.True(detailed.ProjectSizeBytes >= 4096);
        Assert.True(detailed.NightSizeBytes.TryGetValue(nightFolder, out var nightSize));
        Assert.True(nightSize >= 4096);
    }

    [Theory]
    [InlineData("LIGHT")]
    [InlineData("DARK")]
    [InlineData("BIAS")]
    [InlineData("FLAT")]
    public void TryResolveApexAstroLaunchPath_AcceptsProjectAndSupportedFrameNights(string frameFolderName)
    {
        var projectRoot = Path.Combine(_tempRoot, "Telescope", "Project");
        var dataRoot = Path.Combine(projectRoot, "Data");
        var nightRoot = Path.Combine(dataRoot, "NIGHT_2026-12-23");
        var frameRoot = Path.Combine(nightRoot, frameFolderName);
        Directory.CreateDirectory(frameRoot);

        Assert.True(MainViewModel.TryResolveApexAstroLaunchPath(
            projectRoot,
            out var projectLaunchPath,
            out var projectError));
        Assert.Equal(projectRoot, projectLaunchPath);
        Assert.Empty(projectError);

        Assert.True(MainViewModel.TryResolveApexAstroLaunchPath(
            nightRoot,
            out var nightLaunchPath,
            out var nightError));
        Assert.Equal(nightRoot, nightLaunchPath);
        Assert.Empty(nightError);

        Assert.True(MainViewModel.TryResolveApexAstroLaunchPath(
            frameRoot,
            out var frameLaunchPath,
            out var frameError));
        Assert.Equal(frameRoot, frameLaunchPath);
        Assert.Empty(frameError);
    }

    [Theory]
    [InlineData("LIGHT")]
    [InlineData("DARK")]
    [InlineData("BIAS")]
    [InlineData("FLAT")]
    public void ScanDirectory_FindsSupportedFrameFolders(string frameFolderName)
    {
        var sourceRoot = Path.Combine(_tempRoot, "Source");
        var frameRoot = Path.Combine(
            sourceRoot,
            "Telescope",
            "Project",
            "Data",
            "NIGHT_2026-11-18",
            frameFolderName);
        Directory.CreateDirectory(frameRoot);
        File.WriteAllText(
            Path.Combine(frameRoot, "2026-11-18_20-00-00_L_RMS_1.0_HFR_2.0_120.00s.fits"),
            "test");

        var project = Assert.Single(new DirectoryScanner().ScanDirectory(sourceRoot));

        Assert.Single(project.Files);
    }

    [Fact]
    public void ScanProjectDetails_FindsFrameFoldersWithoutParsingFiles()
    {
        var sourceRoot = Path.Combine(_tempRoot, "Source");
        var nightRoot = Path.Combine(
            sourceRoot,
            "Telescope",
            "Project",
            "Data",
            "NIGHT_2026-12-31");
        Directory.CreateDirectory(Path.Combine(nightRoot, "LIGHT"));
        Directory.CreateDirectory(Path.Combine(nightRoot, "BIAS"));
        Directory.CreateDirectory(Path.Combine(nightRoot, "DARK"));
        Directory.CreateDirectory(Path.Combine(nightRoot, "FLAT"));

        var scanner = new DirectoryScanner();
        var skeleton = Assert.Single(scanner.ScanDirectoryStructure(sourceRoot));
        var detailed = scanner.ScanProjectDetails(skeleton);

        Assert.True(detailed.NightFrameFolders.TryGetValue(nightRoot, out var frameFolders));
        Assert.Equal(new[] { "LIGHT", "DARK", "BIAS", "FLAT" }, frameFolders);
    }

    [Fact]
    public void FullScan_ReplacesSkeletonWithoutChangingProjectNames()
    {
        var sourceRoot = Path.Combine(_tempRoot, "Source");
        var projectRoot = Path.Combine(sourceRoot, "Telescope", "Project");
        var lightRoot = Path.Combine(projectRoot, "Data", "NIGHT_2026-11-18", "LIGHT");
        Directory.CreateDirectory(lightRoot);
        File.WriteAllText(Path.Combine(lightRoot, "2026-11-18_20-00-00_L_RMS_1.0_HFR_2.0_120.00s.fits"), "test");

        var scanner = new DirectoryScanner();
        var skeleton = scanner.ScanDirectoryStructure(sourceRoot);
        var full = scanner.ScanDirectory(sourceRoot);

        Assert.Single(skeleton);
        Assert.Empty(skeleton[0].Files);
        Assert.Single(full);
        Assert.Single(full[0].Files);
        Assert.Equal(skeleton[0].TelescopeName, full[0].TelescopeName);
        Assert.Equal(skeleton[0].ProjectName, full[0].ProjectName);
    }

    [Fact]
    public void TryParseVersion_NormalizesReleaseTags()
    {
        Assert.True(ReleaseUpdateService.TryParseVersion("v0.3.0", out var version));
        Assert.Equal(new Version(0, 3, 0), version);
    }

    [Fact]
    public void IsNewerVersion_UsesSemanticOrdering()
    {
        Assert.True(ReleaseUpdateService.IsNewerVersion(
            new Version(0, 2, 0),
            new Version(0, 3, 0)));
        Assert.False(ReleaseUpdateService.IsNewerVersion(
            new Version(0, 3, 0),
            new Version(0, 2, 9)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, true);
        }
    }
}