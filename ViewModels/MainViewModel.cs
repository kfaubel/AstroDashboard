using AstroDashboard.Services;
using AstroDashboard.Models;
using AstroDashboard.Views;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Collections;
using System.Windows.Input;
using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using System.Globalization;
using System.Text;
using Microsoft.Win32;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace AstroDashboard.ViewModels;

public class MainViewModel : BaseViewModel, IDisposable
{
    private static readonly char[] FilterDisplayOrder = ['L', 'R', 'G', 'B', 'S', 'H', 'O'];
    private static readonly string[] FrameFolderNames = ["LIGHT", "DARK", "BIAS", "FLAT"];
    private const string ApexAstroReviewedFileName = ".apexastro.reviewed.json";
    private const string ApexAstroSnrFileName = ".apexastro.snr.json";

    private readonly DirectoryScanner _scanner;
    private readonly PathStateService _pathStateService;
    private ObservableCollection<TreeNodeViewModel> _treeNodes;
    private ObservableCollection<TreeNodeViewModel> _visibleTreeNodes;
    private string _statusMessage;
    private ICommand? _browseCommand;
    private ICommand? _calculateSnrCommand;
    private ICommand? _openNightInApexAstroCommand;
    private ICommand? _openFolderInExplorerCommand;
    private ICommand? _toggleNightReviewCommand;
    private ICommand? _toggleNodeExpansionCommand;
    private ICommand? _settingsCommand;
    private ICommand? _updateCommand;
    private ICommand? _checkForUpdatesCommand;
    private ICommand? _aboutCommand;
    private bool _isDarkModeEnabled;
    private string _selectedPath;
    private List<DirectoryScanner.ProjectData> _allProjects;
    private ObservableCollection<string> _storageDirectories;
    private readonly DispatcherTimer _autoRefreshTimer;
    private readonly DispatcherTimer _fileChangeDebounceTimer;
    private readonly List<FileSystemWatcher> _storageWatchers;
    private readonly SemaphoreSlim _refreshSemaphore;
    private string _lastScanFingerprint;
    private bool _skeletonTreeDisplayed;
    private readonly CopyMappingService _copyMappingService;
    private readonly ObservableCollection<DirectoryMapping> _directoryMappings;
    private readonly ReleaseUpdateService _releaseUpdateService;
    private bool _disposed;
    private bool _pendingStructureFirstRefresh;
    private readonly HashSet<string> _expandedNodeKeys =
        new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<TreeNodeViewModel> TreeNodes
    {
        get => _treeNodes;
        set => SetProperty(ref _treeNodes, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public ObservableCollection<TreeNodeViewModel> VisibleTreeNodes
    {
        get => _visibleTreeNodes;
        set => SetProperty(ref _visibleTreeNodes, value);
    }

    public string SelectedPath
    {
        get => _selectedPath;
        set => SetProperty(ref _selectedPath, value);
    }

    public ObservableCollection<string> StorageDirectories
    {
        get => _storageDirectories;
        set => SetProperty(ref _storageDirectories, value);
    }

    public IReadOnlyList<DirectoryMapping> DirectoryMappings => _directoryMappings.ToArray();

    public bool IsDarkModeEnabled
    {
        get => _isDarkModeEnabled;
        set
        {
            if (_isDarkModeEnabled != value)
            {
                SetProperty(ref _isDarkModeEnabled, value);
                ApplyThemeResources(_isDarkModeEnabled);
                _pathStateService.SaveDarkModePreference(_isDarkModeEnabled);
            }
        }
    }

    public ICommand BrowseCommand => _browseCommand ??= new RelayCommand(_ => BrowseForDirectory());
    public ICommand SettingsCommand => _settingsCommand ??= new RelayCommand(_ => OpenSettings());
    public ICommand CalculateSnrCommand => _calculateSnrCommand ??= new RelayCommand(_ => CalculateSnrForSelectedFolderAsync());
    public ICommand ToggleNodeExpansionCommand => _toggleNodeExpansionCommand ??= new RelayCommand(
        node => ToggleNodeExpansion(node as TreeNodeViewModel),
        node => node is TreeNodeViewModel);
    public ICommand UpdateCommand => _updateCommand ??= new RelayCommand(_ => _ = UpdateDirectoriesAsync());
    public ICommand CheckForUpdatesCommand => _checkForUpdatesCommand ??= new RelayCommand(_ => _ = CheckForUpdatesAsync(showResult: true));
    public ICommand AboutCommand => _aboutCommand ??= new RelayCommand(_ => ShowAbout());
    public ICommand OpenNightInApexAstroCommand => _openNightInApexAstroCommand ??= new RelayCommand(
        path => OpenNightInApexAstro(path as string),
        path => path is string p && !string.IsNullOrWhiteSpace(p));
    public ICommand OpenFolderInExplorerCommand => _openFolderInExplorerCommand ??= new RelayCommand(
        path => OpenFolderInExplorer(path as string),
        path => path is string p && !string.IsNullOrWhiteSpace(p));
    public ICommand ToggleNightReviewCommand => _toggleNightReviewCommand ??= new RelayCommand(
        path => ToggleNightReview(path as string),
        path => path is string p && !string.IsNullOrWhiteSpace(p));
    public ICommand RefreshCommand { get; }

    public MainViewModel()
    {
        _scanner = new DirectoryScanner();
        _pathStateService = new PathStateService();
        _treeNodes = new ObservableCollection<TreeNodeViewModel>();
        _visibleTreeNodes = new ObservableCollection<TreeNodeViewModel>();
        _statusMessage = "Ready";
        _isDarkModeEnabled = _pathStateService.GetDarkModePreference() ?? IsSystemDarkMode();
        _selectedPath = string.Empty;
        _allProjects = new List<DirectoryScanner.ProjectData>();
        _storageDirectories = new ObservableCollection<string>(_pathStateService.GetStorageDirectories());
        _directoryMappings = new ObservableCollection<DirectoryMapping>(_pathStateService.GetDirectoryMappings());
        _copyMappingService = new CopyMappingService();
        _releaseUpdateService = new ReleaseUpdateService();
        _storageWatchers = new List<FileSystemWatcher>();
        _fileChangeDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _fileChangeDebounceTimer.Tick += FileChangeDebounceTimerTick;
        if (_storageDirectories.Count > 0)
        {
            _selectedPath = _storageDirectories[0];
        }
        _refreshSemaphore = new SemaphoreSlim(1, 1);
        _lastScanFingerprint = string.Empty;
        RefreshCommand = new RelayCommand(_ => RefreshCurrentPath());
        _autoRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(1)
        };
        _autoRefreshTimer.Tick += AutoRefreshTimerTick;
        _autoRefreshTimer.Start();
        ConfigureStorageWatchers();
        ApplyThemeResources(_isDarkModeEnabled);

        if (_pathStateService.GetCheckForUpdatesAtStartup())
        {
            _ = CheckForUpdatesAsync(showResult: false);
        }
    }

    private static bool IsSystemDarkMode()
    {
        const string personalizeRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        const string appsUseLightTheme = "AppsUseLightTheme";

        try
        {
            using var personalizeKey = Registry.CurrentUser.OpenSubKey(personalizeRegistryPath);
            if (personalizeKey?.GetValue(appsUseLightTheme) is int value)
            {
                return value == 0;
            }
        }
        catch
        {
            // Default to light theme if system preference cannot be read.
        }

        return false;
    }

    private static void SetBrush(IDictionary resources, string key, string colorHex)
    {
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(colorHex);
        if (resources[key] is SolidColorBrush existingBrush && !existingBrush.IsFrozen)
        {
            existingBrush.Color = color;
            return;
        }

        resources[key] = new SolidColorBrush(color);
    }

    public static bool GetPreferredDarkMode(PathStateService? pathStateService = null)
    {
        var service = pathStateService ?? new PathStateService();
        return service.GetDarkModePreference() ?? IsSystemDarkMode();
    }

    public static void ApplyThemeResources(bool useDarkMode)
    {
        var resources = Application.Current.Resources;
        if (useDarkMode)
        {
            SetBrush(resources, "WindowBackgroundBrush", "#0B1220");
            SetBrush(resources, "SurfaceBrush", "#111827");
            SetBrush(resources, "BorderBrush", "#334155");
            SetBrush(resources, "SectionHeaderBrush", "#1F2937");
            SetBrush(resources, "ColumnHeaderBrush", "#172033");
            SetBrush(resources, "ColumnDividerBrush", "#334155");
            SetBrush(resources, "RowDividerBrush", "#263244");
            SetBrush(resources, "PrimaryTextBrush", "#E5E7EB");
            SetBrush(resources, "SecondaryTextBrush", "#CBD5E1");
            SetBrush(resources, "TreeGlyphHoverBrush", "#FFFFFF");

            SetBrush(resources, "PrimaryButtonBackgroundBrush", "#2563EB");
            SetBrush(resources, "PrimaryButtonForegroundBrush", "#F8FAFC");

            SetBrush(resources, "ReviewActionBackgroundBrush", "#1F2937");
            SetBrush(resources, "ReviewActionBorderBrush", "#475569");
            SetBrush(resources, "ReviewActionForegroundBrush", "#E2E8F0");

            SetBrush(resources, "ReviewStatusPendingBrush", "#FBBF24");
            SetBrush(resources, "ReviewStatusReviewedBrush", "#86EFAC");

            SetBrush(resources, "NodeTypeTelescopeBrush", "#93C5FD");
            SetBrush(resources, "NodeTypeProjectBrush", "#6EE7B7");
            SetBrush(resources, "NodeTypeFilterBrush", "#FDBA74");
            SetBrush(resources, "NodeTypeNightBrush", "#F1F5F9");
            SetBrush(resources, "ProjectMarkerBrush", "#FACC15");

            SetBrush(resources, "ComboBoxBackgroundBrush", "#111827");
            SetBrush(resources, "ComboBoxBorderBrush", "#475569");
            SetBrush(resources, "ComboBoxForegroundBrush", "#E5E7EB");
            SetBrush(resources, "ComboBoxPopupBackgroundBrush", "#0F172A");
            SetBrush(resources, "ComboBoxItemHoverBrush", "#1E3A8A");
            SetBrush(resources, "ComboBoxItemSelectedBrush", "#1D4ED8");
        }
        else
        {
            SetBrush(resources, "WindowBackgroundBrush", "#EEF2F7");
            SetBrush(resources, "SurfaceBrush", "#FFFFFF");
            SetBrush(resources, "BorderBrush", "#CBD5E1");
            SetBrush(resources, "SectionHeaderBrush", "#E2E8F0");
            SetBrush(resources, "ColumnHeaderBrush", "#F8FAFC");
            SetBrush(resources, "ColumnDividerBrush", "#D9E1EC");
            SetBrush(resources, "RowDividerBrush", "#E2E8F0");
            SetBrush(resources, "PrimaryTextBrush", "#0F172A");
            SetBrush(resources, "SecondaryTextBrush", "#334155");
            SetBrush(resources, "TreeGlyphHoverBrush", "#0B1220");

            SetBrush(resources, "PrimaryButtonBackgroundBrush", "#1D4ED8");
            SetBrush(resources, "PrimaryButtonForegroundBrush", "#F8FAFC");

            SetBrush(resources, "ReviewActionBackgroundBrush", "#E2E8F0");
            SetBrush(resources, "ReviewActionBorderBrush", "#94A3B8");
            SetBrush(resources, "ReviewActionForegroundBrush", "#0F172A");

            SetBrush(resources, "ReviewStatusPendingBrush", "#B45309");
            SetBrush(resources, "ReviewStatusReviewedBrush", "#166534");

            SetBrush(resources, "NodeTypeTelescopeBrush", "#1D4ED8");
            SetBrush(resources, "NodeTypeProjectBrush", "#047857");
            SetBrush(resources, "NodeTypeFilterBrush", "#B45309");
            SetBrush(resources, "NodeTypeNightBrush", "#1E293B");
            SetBrush(resources, "ProjectMarkerBrush", "#EAB308");

            SetBrush(resources, "ComboBoxBackgroundBrush", "#FFFFFF");
            SetBrush(resources, "ComboBoxBorderBrush", "#94A3B8");
            SetBrush(resources, "ComboBoxForegroundBrush", "#0F172A");
            SetBrush(resources, "ComboBoxPopupBackgroundBrush", "#FFFFFF");
            SetBrush(resources, "ComboBoxItemHoverBrush", "#DBEAFE");
            SetBrush(resources, "ComboBoxItemSelectedBrush", "#BFDBFE");
        }
    }

    public void LoadInitialPath(string? path)
    {
        if (_storageDirectories.Count == 0 && !string.IsNullOrEmpty(path) && Directory.Exists(path))
        {
            _storageDirectories.Add(path);
            _pathStateService.SaveStorageDirectories(_storageDirectories);
        }

        if (_storageDirectories.Count > 0)
        {
            SelectedPath = _storageDirectories[0];
            ConfigureStorageWatchers();
            StatusMessage = "Scanning storage directories...";
            RequestRefresh(forceRebuild: true, isAutoRefresh: false);
        }
    }

    private void BrowseForDirectory()
    {
        var selectedPath = FolderDialog.SelectFolder("Select the root directory containing astrophotography data", SelectedPath);
        if (!string.IsNullOrEmpty(selectedPath) && Directory.Exists(selectedPath))
        {
            SelectedPath = selectedPath;
            RequestRefresh(forceRebuild: true, isAutoRefresh: false);
        }
    }

    private void RefreshCurrentPath()
    {
        RequestRefresh(forceRebuild: true, isAutoRefresh: false);
    }

    private async Task CheckForUpdatesAsync(bool showResult)
    {
        StatusMessage = "Checking for AstroDashboard updates...";

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var update = await _releaseUpdateService.CheckForUpdateAsync(timeout.Token);

            if (update == null)
            {
                StatusMessage = "AstroDashboard is up to date.";
                if (showResult)
                {
                    ThemedMessageDialog.ShowMessage(
                        Application.Current.MainWindow,
                        "Check for Updates",
                        $"AstroDashboard {ReleaseUpdateService.GetCurrentVersion()} is up to date.");
                }
                return;
            }

            var accepted = ThemedMessageDialog.ShowConfirmation(
                Application.Current.MainWindow,
                "Update Available",
                $"AstroDashboard {update.Version} is available.",
                $"Current version: {ReleaseUpdateService.GetCurrentVersion()}{Environment.NewLine}" +
                $"New version: {update.Version}{Environment.NewLine}" +
                $"Installer: {update.InstallerAsset.Name}{Environment.NewLine}" +
                $"Release page: {update.ReleasePageUrl}",
                okButtonText: "Download and Install",
                cancelButtonText: "Later");

            if (!accepted)
            {
                StatusMessage = $"Update {update.Version} is available.";
                return;
            }

            StatusMessage = $"Downloading AstroDashboard {update.Version}...";
            using var downloadTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            var progress = new Progress<long>(downloaded =>
            {
                StatusMessage = $"Downloading update: {FormatBytes(downloaded)}";
            });
            var installerPath = await _releaseUpdateService.DownloadInstallerAsync(
                update,
                progress,
                downloadTimeout.Token);

            StatusMessage = "Installer downloaded. Launching the installer...";
            _releaseUpdateService.LaunchInstallerAndExit(installerPath);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Update check timed out.";
            if (showResult)
            {
                ThemedMessageDialog.ShowMessage(
                    Application.Current.MainWindow,
                    "Check for Updates",
                    "The update check timed out.");
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not check for updates: {ex.Message}";
            if (showResult)
            {
                ThemedMessageDialog.ShowMessage(
                    Application.Current.MainWindow,
                    "Check for Updates",
                    "Could not check for or download an update.",
                    ex.Message);
            }
        }
    }

    private void ShowAbout()
    {
        var dialog = new AboutDialog
        {
            Owner = Application.Current.MainWindow
        };
        dialog.CheckForUpdatesRequested += (_, _) => _ = CheckForUpdatesAsync(showResult: true);
        dialog.ShowDialog();
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.##} {units[unit]}";
    }

    private async Task UpdateDirectoriesAsync()
    {
        if (_directoryMappings.Count == 0)
        {
            StatusMessage = "No sync directory mappings configured.";
            ThemedMessageDialog.ShowMessage(
                Application.Current.MainWindow,
                "Sync Captures",
                "No sync directory mappings are configured.",
                "Open Settings and add at least one source-to-destination mapping.");
            return;
        }

        var progressWindow = new UpdateProgressWindow
        {
            Owner = Application.Current.MainWindow
        };
        var cancellationTokenSource = new CancellationTokenSource();
        var progress = new Progress<CopyProgressReport>(report =>
        {
            progressWindow.Dispatcher.Invoke(() =>
            {
                progressWindow.UpdateProgress(
                    report.TargetName,
                    report.CompletedFiles,
                    report.TotalFiles,
                    report.CompletedFolders,
                    report.TotalFolders,
                    report.CopiedFolders,
                    report.SkippedFolders,
                    report.ErrorCount,
                    report.Elapsed,
                    report.Status,
                    report.CurrentFile);
            });
        });

        progressWindow.CancelRequested += (_, _) =>
        {
            cancellationTokenSource.Cancel();
            progressWindow.Dispatcher.Invoke(progressWindow.MarkCancelling);
        };

        progressWindow.Show();
        progressWindow.ShowCalculating();

        CopyPreview preview;
        try
        {
            preview = await Task.Run(
                () => _copyMappingService.BuildPreview(_directoryMappings, cancellationTokenSource.Token),
                cancellationTokenSource.Token);
        }
        catch (OperationCanceledException)
        {
            progressWindow.Close();
            StatusMessage = "Update cancelled before copy list was built.";
            cancellationTokenSource.Dispose();
            return;
        }

        if (preview.TotalFoldersToCopy == 0)
        {
            progressWindow.SetCompletedSummary(
                wasCancelled: false,
                copiedFolders: 0,
                skippedFolders: preview.SkippedFolders,
                errorCount: 0,
                errors: Array.Empty<string>());
            progressWindow.MarkCompleted();
            StatusMessage = $"Nothing to copy. Skipped {preview.SkippedFolders} existing destination folder(s).";
            cancellationTokenSource.Dispose();
            return;
        }

        progressWindow.ShowPreview(
            preview.Items,
            preview.SkippedFolders,
            preview.HasUnknownMeasurements);

        var shouldProceed = await progressWindow.WaitForProceedAsync();
        if (!shouldProceed)
        {
            progressWindow.Close();
            StatusMessage = "Update cancelled before copying started.";
            cancellationTokenSource.Dispose();
            return;
        }

        CopyUpdateResult result;
        try
        {
            result = await Task.Run(
                () => _copyMappingService.UpdateCandidates(
                    progressWindow.GetSelectedCandidates(),
                    preview.SkippedFolders,
                    progress,
                    cancellationTokenSource.Token),
                cancellationTokenSource.Token);
        }
        catch (OperationCanceledException)
        {
            result = new CopyUpdateResult(0, 0, 0, Array.Empty<string>(), true);
        }
        catch (Exception ex)
        {
            result = new CopyUpdateResult(0, 0, 1, new[] { ex.Message }, false);
        }

        progressWindow.Dispatcher.Invoke(() =>
        {
            progressWindow.SetCompletedSummary(
                result.WasCancelled,
                result.CopiedFolders,
                result.SkippedFolders,
                result.ErrorCount,
                result.Errors);
            progressWindow.MarkCompleted();
        });

        StatusMessage = result.WasCancelled
            ? $"Update cancelled. Copied {result.CopiedFolders} folder(s); skipped {result.SkippedFolders} existing folder(s)."
            : $"Update complete. Copied {result.CopiedFolders} folder(s); skipped {result.SkippedFolders} existing folder(s); {result.ErrorCount} error(s).";

        cancellationTokenSource.Dispose();
    }

    private void OpenSettings()
    {
        var dialog = new SettingsDialog(
            new List<string>(_storageDirectories),
            new List<DirectoryMapping>(_directoryMappings),
            _pathStateService.GetCheckForUpdatesAtStartup(),
            IsDarkModeEnabled)
        {
            Owner = Application.Current.MainWindow
        };

        if (dialog.ShowDialog() == true)
        {
            _storageDirectories.Clear();
            foreach (var path in dialog.StorageDirectories)
            {
                _storageDirectories.Add(path);
            }

            _directoryMappings.Clear();
            foreach (var mapping in dialog.DirectoryMappings)
            {
                _directoryMappings.Add(mapping);
            }

            _pathStateService.SaveStorageDirectories(_storageDirectories);
            _pathStateService.SaveDirectoryMappings(_directoryMappings);
            _pathStateService.SaveCheckForUpdatesAtStartup(dialog.CheckForUpdatesAtStartup);
            IsDarkModeEnabled = dialog.IsDarkModeEnabled;
            SelectedPath = _storageDirectories.FirstOrDefault() ?? string.Empty;
            ConfigureStorageWatchers();
            RequestRefresh(forceRebuild: true, isAutoRefresh: false);
        }
    }

    /// <summary>
    /// Stops timers/watchers and disposes resources owned by the view model.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _autoRefreshTimer.Stop();
        _autoRefreshTimer.Tick -= AutoRefreshTimerTick;
        _fileChangeDebounceTimer.Stop();
        _fileChangeDebounceTimer.Tick -= FileChangeDebounceTimerTick;
        StopStorageWatchers();
        _refreshSemaphore.Dispose();
        _releaseUpdateService.Dispose();
    }

    private async Task AutoRefreshTickAsync()
    {
        await RefreshCurrentPathAsync(forceRebuild: false, isAutoRefresh: true);
    }

    private async void AutoRefreshTimerTick(object? sender, EventArgs e)
    {
        await AutoRefreshTickAsync();
    }

    private async void FileChangeDebounceTimerTick(object? sender, EventArgs e)
    {
        _fileChangeDebounceTimer.Stop();
        var showSkeletonFirst = _pendingStructureFirstRefresh;
        _pendingStructureFirstRefresh = false;
        await RefreshCurrentPathAsync(
            forceRebuild: false,
            isAutoRefresh: true,
            showSkeletonFirst: showSkeletonFirst,
            waitForLock: true);
    }

    private void ConfigureStorageWatchers()
    {
        StopStorageWatchers();

        foreach (var storageDirectory in _storageDirectories
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var watcher = new FileSystemWatcher(storageDirectory)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName |
                               NotifyFilters.DirectoryName |
                               NotifyFilters.LastWrite |
                               NotifyFilters.CreationTime |
                               NotifyFilters.Size
            };

            watcher.Created += StorageWatcherOnChanged;
            watcher.Changed += StorageWatcherOnChanged;
            watcher.Deleted += StorageWatcherOnChanged;
            watcher.Renamed += StorageWatcherOnRenamed;
            watcher.Error += StorageWatcherOnError;
            watcher.EnableRaisingEvents = true;
            _storageWatchers.Add(watcher);
        }
    }

    private void StopStorageWatchers()
    {
        foreach (var watcher in _storageWatchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Created -= StorageWatcherOnChanged;
            watcher.Changed -= StorageWatcherOnChanged;
            watcher.Deleted -= StorageWatcherOnChanged;
            watcher.Renamed -= StorageWatcherOnRenamed;
            watcher.Error -= StorageWatcherOnError;
            watcher.Dispose();
        }

        _storageWatchers.Clear();
    }

    private void StorageWatcherOnChanged(object sender, FileSystemEventArgs e)
    {
        QueueRefreshFromFileSystemEvent(ShouldUseStructureFirstForEvent(e));
    }

    private void StorageWatcherOnRenamed(object sender, RenamedEventArgs e)
    {
        QueueRefreshFromFileSystemEvent(ShouldUseStructureFirstForRename(e));
    }

    private void StorageWatcherOnError(object sender, ErrorEventArgs e)
    {
        QueueRefreshFromFileSystemEvent(showSkeletonFirst: false);
    }

    private void QueueRefreshFromFileSystemEvent(bool showSkeletonFirst)
    {
        if (_disposed)
        {
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            return;
        }

        _ = dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed)
            {
                return;
            }

            _pendingStructureFirstRefresh = _pendingStructureFirstRefresh || showSkeletonFirst;
            _fileChangeDebounceTimer.Stop();
            _fileChangeDebounceTimer.Start();
        }));
    }

    private static bool ShouldUseStructureFirstForEvent(FileSystemEventArgs e)
    {
        return e.ChangeType switch
        {
            WatcherChangeTypes.Changed => false,
            WatcherChangeTypes.Created or WatcherChangeTypes.Deleted => IsLikelyDirectoryPath(e.FullPath),
            _ => false
        };
    }

    private static bool ShouldUseStructureFirstForRename(RenamedEventArgs e)
    {
        return IsLikelyDirectoryPath(e.FullPath) || IsLikelyDirectoryPath(e.OldFullPath);
    }

    private static bool IsLikelyDirectoryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (Directory.Exists(path))
        {
            return true;
        }

        return string.IsNullOrEmpty(Path.GetExtension(path));
    }

    private void RequestRefresh(bool forceRebuild, bool isAutoRefresh)
    {
        _ = RefreshCurrentPathAsync(forceRebuild, isAutoRefresh);
    }

    private async Task RefreshCurrentPathAsync(
        bool forceRebuild,
        bool isAutoRefresh,
        bool showSkeletonFirst = false,
        bool waitForLock = false)
    {
        var existingDirectories = _storageDirectories
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (existingDirectories.Count == 0)
        {
            if (!isAutoRefresh)
            {
                StatusMessage = "Please configure at least one storage directory";
            }

            return;
        }

        bool lockAcquired;
        if (waitForLock)
        {
            await _refreshSemaphore.WaitAsync();
            lockAcquired = true;
        }
        else
        {
            lockAcquired = isAutoRefresh
                ? await _refreshSemaphore.WaitAsync(0)
                : await _refreshSemaphore.WaitAsync(TimeSpan.FromSeconds(5));
        }

        if (!lockAcquired)
        {
            return;
        }

        try
        {
            if (!isAutoRefresh)
            {
                StatusMessage = "Scanning directory...";
            }

            _pathStateService.SaveLastPath(existingDirectories[0]);
            var shouldShowSkeletonFirst = showSkeletonFirst || !isAutoRefresh;
            var skeletonProjects = shouldShowSkeletonFirst
                ? await Task.Run(() =>
            {
                var combinedProjects = new List<DirectoryScanner.ProjectData>();
                foreach (var storageDirectory in existingDirectories)
                {
                    combinedProjects.AddRange(_scanner.ScanDirectoryStructure(storageDirectory));
                }

                return combinedProjects;
            })
                : null;

            if (skeletonProjects != null)
            {
                _allProjects = skeletonProjects;
                _skeletonTreeDisplayed = skeletonProjects.Count > 0;
                if (_allProjects.Count == 0)
                {
                    StatusMessage = "No astrophotography data found.";
                    TreeNodes.Clear();
                    VisibleTreeNodes.Clear();
                }
                else
                {
                    BuildTreeStructure();
                    StatusMessage = isAutoRefresh
                        ? "Detected changes. Loading project details..."
                        : "Loading project details...";
                }
            }

            var scannedProjects = new List<DirectoryScanner.ProjectData>();
            foreach (var storageDirectory in existingDirectories)
            {
                var storageSkeletons = skeletonProjects?.Where(project =>
                    string.Equals(project.StoragePath, storageDirectory, StringComparison.OrdinalIgnoreCase))
                    .ToList() ?? new List<DirectoryScanner.ProjectData>();

                if (skeletonProjects == null)
                {
                    storageSkeletons = _scanner.ScanDirectoryStructure(storageDirectory);
                }

                var detailedStorageProjects = new List<DirectoryScanner.ProjectData>();
                foreach (var skeletonProject in storageSkeletons)
                {
                    var detailedProject = await Task.Run(() => _scanner.ScanProjectDetails(skeletonProject));
                    detailedStorageProjects.Add(detailedProject);
                    scannedProjects.Add(detailedProject);

                    if (!isAutoRefresh)
                    {
                        _allProjects = new List<DirectoryScanner.ProjectData>(scannedProjects);
                        if (_allProjects.Count > 0)
                        {
                            BuildTreeStructure();
                            StatusMessage =
                                $"Loaded {scannedProjects.Count} of {skeletonProjects?.Count ?? storageSkeletons.Count} project(s)...";
                        }
                    }
                }
            }
            var currentFingerprint = CreateScanFingerprint(scannedProjects);
            var fingerprintChanged = !string.Equals(_lastScanFingerprint, currentFingerprint, StringComparison.Ordinal);
            var hasChanges = forceRebuild || fingerprintChanged || _skeletonTreeDisplayed;
            _allProjects = scannedProjects;

            if (!hasChanges)
            {
                return;
            }

            _lastScanFingerprint = currentFingerprint;
            _skeletonTreeDisplayed = false;

            if (_allProjects.Count == 0)
            {
                StatusMessage = "No astrophotography data found.";
                TreeNodes.Clear();
                VisibleTreeNodes.Clear();
                return;
            }

            BuildTreeStructure();
            StatusMessage = isAutoRefresh
                ? $"Updated {_allProjects.Count} project(s) at {DateTime.Now:HH:mm:ss}"
                : $"Loaded {_allProjects.Count} project(s)";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
            TreeNodes.Clear();
            VisibleTreeNodes.Clear();
        }
        finally
        {
            _refreshSemaphore.Release();
        }
    }

    private async void CalculateSnrForSelectedFolderAsync()
    {
        const string computeSnrExecutablePath = @"C:\Users\ken\AppData\Local\ApexAstro-win-x64-local\compute-snr.exe";

        if (!File.Exists(computeSnrExecutablePath))
        {
            StatusMessage = "compute-snr executable not found.";
            ThemedMessageDialog.ShowMessage(
                Application.Current.MainWindow,
                "Calculate SNR",
                "Could not find compute-snr.",
                computeSnrExecutablePath);
            return;
        }

        var selectedPath = FolderDialog.SelectFolder("Select a folder to search for LIGHT directories", SelectedPath);
        if (string.IsNullOrWhiteSpace(selectedPath) || !Directory.Exists(selectedPath))
        {
            return;
        }

        StatusMessage = "Searching for LIGHT directories...";
        var lightDirectories = FindLightDirectories(selectedPath).ToList();

        if (lightDirectories.Count == 0)
        {
            StatusMessage = "No LIGHT directories found.";
            ThemedMessageDialog.ShowMessage(
                Application.Current.MainWindow,
                "Calculate SNR",
                "No folders named LIGHT were found under the selected directory.");
            return;
        }

        StatusMessage = "Checking SNR freshness...";
        var outOfDateSnrFolders = FindOutOfDateSnrFolders(lightDirectories).ToList();
        if (outOfDateSnrFolders.Count == 0)
        {
            StatusMessage = "All SNR values are up to date.";
            ThemedMessageDialog.ShowMessage(
                Application.Current.MainWindow,
                "Calculate SNR",
                "All LIGHT folders have up-to-date SNR values.");
            return;
        }

        var previewCount = Math.Min(outOfDateSnrFolders.Count, 50);
        var previewLines = outOfDateSnrFolders
            .Take(previewCount)
            .Select(folder => folder.LightDirectoryPath)
            .ToList();
        var additionalCount = outOfDateSnrFolders.Count - previewCount;
        if (additionalCount > 0)
        {
            previewLines.Add($"...and {additionalCount} more folder(s)");
        }

        var confirmationAccepted = ThemedMessageDialog.ShowConfirmation(
            Application.Current.MainWindow,
            "Calculate SNR",
            "Update SNR value?",
            string.Join(Environment.NewLine, previewLines),
            okButtonText: "Update",
            cancelButtonText: "Cancel");
        if (!confirmationAccepted)
        {
            StatusMessage = "SNR calculation cancelled by user.";
            return;
        }

        var targetLightDirectories = outOfDateSnrFolders
            .Select(folder => folder.LightDirectoryPath)
            .ToList();

        var progressWindow = new SnrProgressWindow
        {
            Owner = Application.Current.MainWindow
        };
        var cancellationTokenSource = new CancellationTokenSource();
        var processLock = new object();
        Process? activeProcess = null;

        void AppendLine(string message)
        {
            progressWindow.Dispatcher.Invoke(() => progressWindow.AppendLine(message));
        }

        progressWindow.CancelRequested += (_, _) =>
        {
            cancellationTokenSource.Cancel();

            Process? processToCancel = null;
            lock (processLock)
            {
                processToCancel = activeProcess;
            }

            if (processToCancel != null)
            {
                TryKillProcess(processToCancel);
            }

            progressWindow.Dispatcher.Invoke(progressWindow.MarkCancelling);
            AppendLine("Cancellation requested...");
        };

        progressWindow.Show();
    AppendLine($"Found {targetLightDirectories.Count} out-of-date LIGHT folder(s) to process.");

        var processedCount = 0;
        var failedCount = 0;
        var wasCancelled = false;

        try
        {
            foreach (var lightDirectory in targetLightDirectories)
            {
                if (cancellationTokenSource.IsCancellationRequested)
                {
                    wasCancelled = true;
                    break;
                }

                AppendLine($"Starting folder: {lightDirectory}");

                int exitCode;
                try
                {
                    exitCode = await RunComputeSnrAsync(
                        computeSnrExecutablePath,
                        lightDirectory,
                        AppendLine,
                        cancellationTokenSource.Token,
                        processLock,
                        process => activeProcess = process);
                }
                catch (OperationCanceledException)
                {
                    wasCancelled = true;
                    break;
                }

                processedCount++;
                if (exitCode == 0)
                {
                    AppendLine($"Completed folder: {lightDirectory}");
                }
                else
                {
                    failedCount++;
                    AppendLine($"Failed folder (exit code {exitCode}): {lightDirectory}");
                }

                AppendLine(string.Empty);
            }
        }
        finally
        {
            lock (processLock)
            {
                activeProcess = null;
            }
            cancellationTokenSource.Dispose();

            if (wasCancelled)
            {
                AppendLine("Cancelled.");
                StatusMessage = $"SNR calculation cancelled after {processedCount} folder(s).";
            }
            else
            {
                AppendLine($"Completed. Processed {processedCount} folder(s), failures: {failedCount}.");
                StatusMessage = $"Processed {processedCount} LIGHT director{(processedCount == 1 ? "y" : "ies")}.";
            }

            progressWindow.Dispatcher.Invoke(progressWindow.MarkCompleted);
        }
    }

    private static IEnumerable<OutOfDateSnrFolder> FindOutOfDateSnrFolders(IEnumerable<string> lightDirectories)
    {
        foreach (var lightDirectory in lightDirectories)
        {
            var outOfDateReason = GetOutOfDateSnrReason(lightDirectory);
            if (outOfDateReason != null)
            {
                yield return new OutOfDateSnrFolder(lightDirectory, outOfDateReason);
            }
        }
    }

    private static string? GetOutOfDateSnrReason(string lightDirectory)
    {
        var snrFilePath = Path.Combine(lightDirectory, ApexAstroSnrFileName);
        if (!File.Exists(snrFilePath))
        {
            return "missing SNR file";
        }

        if (!TryReadSnrComputedUtc(snrFilePath, out var computedUtc))
        {
            return "invalid or missing ComputedUtc";
        }

        if (TryGetLatestDataFileTimestampUtc(lightDirectory, out var latestDataFileUtc)
            && latestDataFileUtc > computedUtc)
        {
            return "data newer than SNR";
        }

        return null;
    }

    private static bool TryReadSnrComputedUtc(string snrFilePath, out DateTime computedUtc)
    {
        computedUtc = default;

        try
        {
            var json = File.ReadAllText(snrFilePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !TryGetPropertyCaseInsensitive(document.RootElement, "ComputedUtc", out var computedElement) ||
                computedElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var computedText = computedElement.GetString();
            if (string.IsNullOrWhiteSpace(computedText))
            {
                return false;
            }

            return DateTime.TryParse(
                computedText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out computedUtc);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetLatestDataFileTimestampUtc(string lightDirectory, out DateTime latestUtc)
    {
        latestUtc = DateTime.MinValue;

        try
        {
            var dataFiles = Directory.EnumerateFiles(lightDirectory)
                .Where(path => !Path.GetFileName(path).Equals(ApexAstroSnrFileName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (dataFiles.Count == 0)
            {
                return false;
            }

            latestUtc = dataFiles.Max(File.GetLastWriteTimeUtc);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task<int> RunComputeSnrAsync(
        string executablePath,
        string lightDirectory,
        Action<string> appendLine,
        CancellationToken cancellationToken,
        object processLock,
        Action<Process?> setActiveProcess)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add("--snr");
        startInfo.ArgumentList.Add("-d");
        startInfo.ArgumentList.Add(lightDirectory);

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };

        process.OutputDataReceived += (_, eventArgs) =>
        {
            if (!string.IsNullOrEmpty(eventArgs.Data))
            {
                appendLine(eventArgs.Data);
            }
        };

        process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (!string.IsNullOrEmpty(eventArgs.Data))
            {
                appendLine($"ERR: {eventArgs.Data}");
            }
        };

        if (!process.Start())
        {
            appendLine("Failed to start compute-snr.");
            return -1;
        }

        lock (processLock)
        {
            setActiveProcess(process);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(process);
            throw;
        }
        finally
        {
            lock (processLock)
            {
                setActiveProcess(null);
            }
        }

        return process.ExitCode;
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Process has already exited.
        }
        catch (NotSupportedException)
        {
            // Process exit handling failed; ignore during cancellation.
        }
        catch (Win32Exception)
        {
            // Process may have already terminated.
        }
    }

    private static IEnumerable<string> FindLightDirectories(string rootPath)
    {
        var stack = new Stack<string>();
        stack.Push(rootPath);

        while (stack.Count > 0)
        {
            var currentPath = stack.Pop();
            IEnumerable<string> childDirectories;

            try
            {
                childDirectories = Directory.EnumerateDirectories(currentPath);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var childDirectory in childDirectories)
            {
                if (string.Equals(Path.GetFileName(childDirectory), "LIGHT", StringComparison.OrdinalIgnoreCase))
                {
                    yield return childDirectory;
                }

                stack.Push(childDirectory);
            }
        }
    }

    private static string RunComputeSnr(string executablePath, string lightDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add("--snr");
        startInfo.ArgumentList.Add("-d");
        startInfo.ArgumentList.Add(lightDirectory);

        using var process = Process.Start(startInfo);
        if (process == null)
        {
            return "Failed to start compute-snr.";
        }

        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        if (!string.IsNullOrWhiteSpace(stdout))
        {
            return stdout;
        }

        if (!string.IsNullOrWhiteSpace(stderr))
        {
            return $"No stdout returned. STDERR:\n{stderr}";
        }

        return $"No output returned. Exit code: {process.ExitCode}";
    }

    private string CreateScanFingerprint(IEnumerable<DirectoryScanner.ProjectData> projects)
    {
        var fingerprintBuilder = new StringBuilder();
        var nightPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var project in projects
            .OrderBy(p => p.TelescopeName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.ProjectName, StringComparer.OrdinalIgnoreCase))
        {
            fingerprintBuilder.Append(project.StoragePath)
                .Append('|')
                .Append(project.StorageName)
                .Append('|')
                .Append(project.TelescopeName)
                .Append('|')
                .Append(project.ProjectName)
                .Append('|')
                .Append(project.Files.Count)
                .Append('|')
                .Append(project.ProjectSizeBytes)
                .AppendLine();

            foreach (var nightSize in project.NightSizeBytes
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                fingerprintBuilder.Append(nightSize.Key)
                    .Append("|size:")
                    .Append(nightSize.Value)
                    .AppendLine();
            }

            foreach (var nightFrames in project.NightFrameFolders
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                nightPaths.Add(Path.GetFullPath(nightFrames.Key));
                foreach (var frameFolderName in nightFrames.Value
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
                {
                    fingerprintBuilder.Append(nightFrames.Key)
                        .Append("|frame:")
                        .Append(frameFolderName)
                        .AppendLine();
                }
            }

            foreach (var file in project.Files
                .OrderBy(f => f.NightFolderPath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(f => f.FileName, StringComparer.OrdinalIgnoreCase))
            {
                fingerprintBuilder.Append(file.NightFolderPath)
                    .Append('|')
                    .Append(file.FileName)
                    .Append('|')
                    .Append(string.IsNullOrWhiteSpace(file.FrameFolderName) ? "LIGHT" : file.FrameFolderName)
                    .Append('|')
                    .Append(file.Date.ToString("O", CultureInfo.InvariantCulture))
                    .Append('|')
                    .Append(file.Filter)
                    .Append('|')
                    .Append(file.ExposureSeconds.ToString("G17", CultureInfo.InvariantCulture))
                    .Append('|')
                    .Append(file.Rms.ToString("G17", CultureInfo.InvariantCulture))
                    .Append('|')
                    .Append(file.Hfr.ToString("G17", CultureInfo.InvariantCulture))
                    .AppendLine();

                if (!string.IsNullOrWhiteSpace(file.NightFolderPath))
                {
                    nightPaths.Add(Path.GetFullPath(file.NightFolderPath));
                }
            }
        }

        foreach (var nightPath in nightPaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var frameFolderName in FrameFolderNames)
            {
                AppendFileStateFingerprint(
                    fingerprintBuilder,
                    Path.Combine(nightPath, frameFolderName, ApexAstroReviewedFileName));
            }
            AppendFileStateFingerprint(fingerprintBuilder, Path.Combine(nightPath, ApexAstroReviewedFileName));
            AppendFileStateFingerprint(fingerprintBuilder, Path.Combine(nightPath, "LIGHT", ApexAstroSnrFileName));

            var parentPath = Path.GetDirectoryName(nightPath);
            if (!string.IsNullOrWhiteSpace(parentPath))
            {
                AppendFileStateFingerprint(fingerprintBuilder, Path.Combine(parentPath, ApexAstroReviewedFileName));
            }
        }

        return fingerprintBuilder.ToString();
    }

    private static void AppendFileStateFingerprint(StringBuilder fingerprintBuilder, string filePath)
    {
        var normalizedPath = Path.GetFullPath(filePath);
        fingerprintBuilder.Append(normalizedPath).Append('|');

        if (!File.Exists(normalizedPath))
        {
            fingerprintBuilder.AppendLine("missing");
            return;
        }

        try
        {
            var fileInfo = new FileInfo(normalizedPath);
            fingerprintBuilder.Append(fileInfo.Length)
                .Append('|')
                .Append(fileInfo.LastWriteTimeUtc.Ticks)
                .AppendLine();
        }
        catch (IOException)
        {
            fingerprintBuilder.AppendLine("io-error");
        }
        catch (UnauthorizedAccessException)
        {
            fingerprintBuilder.AppendLine("access-error");
        }
    }

    private void BuildTreeStructure()
    {
        var previouslyExpandedNodeKeys = CaptureExpandedNodeKeys(TreeNodes);
        foreach (var expandedNodeKey in previouslyExpandedNodeKeys)
        {
            _expandedNodeKeys.Add(expandedNodeKey);
        }
        TreeNodes.Clear();

        var storageGroups = _allProjects
            .GroupBy(p => p.StoragePath, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var storageGroup in storageGroups)
        {
            var storagePath = storageGroup.Key;
            var storageName = storageGroup
                .Select(p => p.StorageName)
                .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))
                ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(storagePath));
            var storageNode = new TreeNodeViewModel(storageName, "Storage", associatedData: storagePath);
            storageNode.IsExpanded = true;

            var telescopeGroups = storageGroup
                .GroupBy(p => p.TelescopeName)
                .OrderBy(g => g.Key);

            foreach (var telescopeGroup in telescopeGroups)
            {
                var telescopeNode = new TreeNodeViewModel(telescopeGroup.Key, "Telescope");
                telescopeNode.IsExpanded = true;

                var projectGroups = telescopeGroup
                    .GroupBy(p => p.ProjectName)
                    .OrderBy(g => g.Key);

                foreach (var projectGroup in projectGroups)
                {
                    var projectFiles = projectGroup.SelectMany(p => p.Files).ToList();
                    var hasVisibleSiblingFoldersBesidesData = projectGroup.Any(p => p.HasVisibleSiblingFoldersBesidesData);
                    var projectFilterSnrSamples = new Dictionary<char, List<SnrSample>>();
                    var projectFilterSubordinateCounts = new Dictionary<char, int>();
                    var nightNodes = new List<TreeNodeViewModel>();
                    var totalNightCount = 0;
                    var reviewedNightCount = 0;
                    var nightsWithSnrDataCount = 0;
                    var projectFolderPath = projectGroup
                        .Select(p => p.ProjectFolderPath)
                        .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path))
                        ?? string.Empty;

                    var nightFilterSnrByPath = BuildNightFilterSnrMap(projectFiles);
                    var nightFrameFolders = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var project in projectGroup)
                    {
                        foreach (var pair in project.NightFrameFolders)
                        {
                            if (!nightFrameFolders.TryGetValue(pair.Key, out var frameFolders))
                            {
                                frameFolders = new List<string>();
                                nightFrameFolders[pair.Key] = frameFolders;
                            }

                            foreach (var frameFolderName in pair.Value)
                            {
                                if (!frameFolders.Contains(frameFolderName, StringComparer.OrdinalIgnoreCase))
                                {
                                    frameFolders.Add(frameFolderName);
                                }
                            }
                        }
                    }

                    foreach (var file in projectFiles
                        .Where(file => !string.IsNullOrWhiteSpace(file.NightFolderPath)))
                    {
                        if (!nightFrameFolders.TryGetValue(file.NightFolderPath, out var frameFolders))
                        {
                            frameFolders = new List<string>();
                            nightFrameFolders[file.NightFolderPath] = frameFolders;
                        }

                        var parsedFrameFolderName = string.IsNullOrWhiteSpace(file.FrameFolderName)
                            ? "LIGHT"
                            : file.FrameFolderName;
                        if (!frameFolders.Contains(parsedFrameFolderName, StringComparer.OrdinalIgnoreCase))
                        {
                            frameFolders.Add(parsedFrameFolderName);
                        }
                    }

                    foreach (var nightFramePair in nightFrameFolders
                        .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        var nightFolderPath = nightFramePair.Key;
                        var nightFolderName = Path.GetFileName(nightFolderPath);

                        foreach (var frameFolderName in nightFramePair.Value
                            .OrderBy(name => Array.IndexOf(FrameFolderNames, name)))
                        {
                            totalNightCount++;
                            var frameFolderPath = Path.Combine(nightFolderPath, frameFolderName);
                            var isReviewed = IsNightReviewed(nightFolderPath);
                            if (isReviewed)
                            {
                                reviewedNightCount++;
                            }
                            if (nightFilterSnrByPath.TryGetValue(nightFolderPath, out var nightSnrData) &&
                                nightSnrData.Count > 0 &&
                                string.Equals(frameFolderName, "LIGHT", StringComparison.OrdinalIgnoreCase))
                            {
                                nightsWithSnrDataCount++;
                            }

                            var frameGroup = projectFiles
                                .Where(file =>
                                    string.Equals(file.NightFolderPath, nightFolderPath, StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals(
                                        string.IsNullOrWhiteSpace(file.FrameFolderName) ? "LIGHT" : file.FrameFolderName,
                                        frameFolderName,
                                        StringComparison.OrdinalIgnoreCase))
                                .ToList();

                            var displayName = string.Equals(frameFolderName, "LIGHT", StringComparison.OrdinalIgnoreCase)
                                ? nightFolderName
                                : $"{nightFolderName} {frameFolderName}";

                            var nightNode = new TreeNodeViewModel(
                                displayName,
                                "Night",
                                associatedData: frameFolderPath,
                                reviewed: isReviewed,
                                fileCount: frameGroup.Count,
                                totalExposureMinutes: frameGroup.Count == 0 ? 0 : frameGroup.Sum(f => f.ExposureMinutes),
                                projectSizeBytes: projectGroup
                                    .Select(p => p.NightSizeBytes.TryGetValue(nightFolderPath, out var size) ? (long?)size : null)
                                    .FirstOrDefault(size => size.HasValue),
                                averageRms: frameGroup.Count == 0 ? null : frameGroup.Average(f => f.Rms),
                                averageHfr: frameGroup.Count == 0 ? null : frameGroup.Average(f => f.Hfr),
                                maxRms: frameGroup.Count == 0 ? null : frameGroup.Max(f => f.Rms),
                                maxHfr: frameGroup.Count == 0 ? null : frameGroup.Max(f => f.Hfr));

                            var filterGroups = frameGroup
                            .GroupBy(f => f.Filter)
                            .OrderBy(g => GetFilterSortOrder(g.Key));

                        foreach (var filterGroup in filterGroups)
                        {
                            var filterKey = filterGroup.Key;
                            if (!projectFilterSubordinateCounts.TryGetValue(filterKey, out var subordinateCount))
                            {
                                subordinateCount = 0;
                            }
                            projectFilterSubordinateCounts[filterKey] = subordinateCount + 1;

                            double? nightSnr = null;
                            SnrSample? snrSample = null;
                            if (TryGetNightFilterSnr(nightFilterSnrByPath, nightFolderPath, filterKey, out var foundSample))
                            {
                                snrSample = foundSample;
                                nightSnr = foundSample.MeanTemporalSnr;
                            }

                            var filterNode = new TreeNodeViewModel(
                                filterKey.ToString(),
                                "Filter",
                                fileCount: filterGroup.Count(),
                                totalExposureMinutes: filterGroup.Sum(f => f.ExposureMinutes),
                                averageRms: filterGroup.Average(f => f.Rms),
                                averageHfr: filterGroup.Average(f => f.Hfr),
                                snr: nightSnr,
                                maxRms: filterGroup.Max(f => f.Rms),
                                maxHfr: filterGroup.Max(f => f.Hfr));

                            if (snrSample != null)
                            {
                                if (!projectFilterSnrSamples.TryGetValue(filterKey, out var samples))
                                {
                                    samples = new List<SnrSample>();
                                    projectFilterSnrSamples[filterKey] = samples;
                                }

                                samples.Add(snrSample);
                            }

                            nightNode.AddChild(filterNode);
                        }

                            nightNodes.Add(nightNode);
                        }
                    }

                    var projectNode = new TreeNodeViewModel(
                        projectGroup.Key,
                        "Project",
                        associatedData: projectFolderPath,
                        fileCount: projectFiles.Count,
                        totalExposureMinutes: projectFiles.Sum(f => f.ExposureMinutes),
                        projectSizeBytes: projectGroup
                            .Select(p => p.ProjectSizeBytes)
                            .Where(size => size >= 0)
                            .Distinct()
                            .FirstOrDefault(),
                        averageRms: projectFiles.Any() ? projectFiles.Average(f => f.Rms) : null,
                        averageHfr: projectFiles.Any() ? projectFiles.Average(f => f.Hfr) : null,
                        maxRms: projectFiles.Any() ? projectFiles.Max(f => f.Rms) : null,
                        maxHfr: projectFiles.Any() ? projectFiles.Max(f => f.Hfr) : null,
                        reviewedNightCount: reviewedNightCount,
                        totalNightCount: totalNightCount,
                        markerText: hasVisibleSiblingFoldersBesidesData ? "★" : string.Empty);
                    projectNode.IsExpanded = false;

                    foreach (var filter in FilterDisplayOrder)
                    {
                        var filterFiles = projectFiles.Where(f => f.Filter == filter).ToList();
                        if (filterFiles.Count == 0)
                        {
                            continue;
                        }

                        double? aggregateSnr = null;
                        var requiredSubordinateCount = projectFilterSubordinateCounts.TryGetValue(filter, out var count)
                            ? count
                            : 0;

                        var allNightsHaveSnr = totalNightCount > 0 && nightsWithSnrDataCount == totalNightCount;
                        if (allNightsHaveSnr &&
                            TryGetAggregateSnr(projectFilterSnrSamples, filter, requiredSubordinateCount, out var snr))
                        {
                            aggregateSnr = snr;
                        }

                        projectNode.AddChild(new TreeNodeViewModel(
                            filter.ToString(),
                            "Filter",
                            fileCount: filterFiles.Count,
                            totalExposureMinutes: filterFiles.Sum(f => f.ExposureMinutes),
                            averageRms: filterFiles.Any() ? filterFiles.Average(f => f.Rms) : null,
                            averageHfr: filterFiles.Any() ? filterFiles.Average(f => f.Hfr) : null,
                            snr: aggregateSnr,
                            maxRms: filterFiles.Any() ? filterFiles.Max(f => f.Rms) : null,
                            maxHfr: filterFiles.Any() ? filterFiles.Max(f => f.Hfr) : null));
                    }

                    foreach (var nightNode in nightNodes)
                    {
                        projectNode.AddChild(nightNode);
                    }

                    telescopeNode.AddChild(projectNode);
                }

                storageNode.AddChild(telescopeNode);
            }

            TreeNodes.Add(storageNode);
        }

        RestoreExpandedNodeState(TreeNodes, previouslyExpandedNodeKeys);
        RefreshVisibleTreeNodes();
    }

    private static HashSet<string> CaptureExpandedNodeKeys(IEnumerable<TreeNodeViewModel> nodes)
    {
        var expandedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes)
        {
            CaptureExpandedNodeKeys(node, expandedKeys, new List<string>());
        }

        return expandedKeys;
    }

    private static void CaptureExpandedNodeKeys(TreeNodeViewModel node, HashSet<string> expandedKeys, List<string> ancestors)
    {
        var nodePath = new List<string>(ancestors)
        {
            GetNodeIdentity(node)
        };

        if (node.IsExpanded)
        {
            expandedKeys.Add(string.Join("/", nodePath));
        }

        foreach (var child in node.Children)
        {
            CaptureExpandedNodeKeys(child, expandedKeys, nodePath);
        }
    }

    private void RestoreExpandedNodeState(IEnumerable<TreeNodeViewModel> nodes, HashSet<string> expandedKeys)
    {
        foreach (var node in nodes)
        {
            RestoreExpandedNodeState(node, expandedKeys, new List<string>());
        }
    }

    private void RestoreExpandedNodeState(TreeNodeViewModel node, HashSet<string> expandedKeys, List<string> ancestors)
    {
        var nodePath = new List<string>(ancestors)
        {
            GetNodeIdentity(node)
        };

        if (expandedKeys.Contains(string.Join("/", nodePath)) ||
            _expandedNodeKeys.Contains(string.Join("/", nodePath)))
        {
            node.IsExpanded = true;
        }
        else if (node.NodeType == "Telescope")
        {
            node.IsExpanded = true;
        }

        foreach (var child in node.Children)
        {
            RestoreExpandedNodeState(child, expandedKeys, nodePath);
        }
    }

    private static string GetNodeIdentity(TreeNodeViewModel node)
    {
        if (!string.IsNullOrWhiteSpace(node.AssociatedData))
        {
            return $"{node.NodeType}:{node.AssociatedData}";
        }

        return $"{node.NodeType}:{node.Name}";
    }

    private static string? FindNodePath(
        IEnumerable<TreeNodeViewModel> nodes,
        TreeNodeViewModel targetNode)
    {
        foreach (var node in nodes)
        {
            var foundPath = FindNodePath(node, targetNode, new List<string>());
            if (!string.IsNullOrWhiteSpace(foundPath))
            {
                return foundPath;
            }
        }

        return null;
    }

    private static string? FindNodePath(
        TreeNodeViewModel node,
        TreeNodeViewModel targetNode,
        List<string> ancestors)
    {
        var nodePath = new List<string>(ancestors)
        {
            GetNodeIdentity(node)
        };

        if (ReferenceEquals(node, targetNode))
        {
            return string.Join("/", nodePath);
        }

        foreach (var child in node.Children)
        {
            var foundPath = FindNodePath(child, targetNode, nodePath);
            if (!string.IsNullOrWhiteSpace(foundPath))
            {
                return foundPath;
            }
        }

        return null;
    }

    private void ToggleNodeExpansion(TreeNodeViewModel? node)
    {
        if (node == null || !node.HasChildren)
        {
            return;
        }

        node.IsExpanded = !node.IsExpanded;
        var nodePath = FindNodePath(TreeNodes, node);
        if (!string.IsNullOrWhiteSpace(nodePath))
        {
            if (node.IsExpanded)
            {
                _expandedNodeKeys.Add(nodePath);
            }
            else
            {
                _expandedNodeKeys.Remove(nodePath);
            }
        }

        RefreshVisibleTreeNodes();
    }

    private void RefreshVisibleTreeNodes()
    {
        VisibleTreeNodes.Clear();

        foreach (var rootNode in TreeNodes)
        {
            AddVisibleNodeRecursive(rootNode);
        }
    }

    private void AddVisibleNodeRecursive(TreeNodeViewModel node)
    {
        VisibleTreeNodes.Add(node);

        if (!node.IsExpanded)
        {
            return;
        }

        foreach (var child in node.Children)
        {
            AddVisibleNodeRecursive(child);
        }
    }

    private static int GetFilterSortOrder(char filter)
    {
        var index = Array.IndexOf(FilterDisplayOrder, filter);
        return index >= 0 ? index : 99;
    }

    private static Dictionary<string, Dictionary<char, SnrSample>> BuildNightFilterSnrMap(IEnumerable<AstronomyData> projectFiles)
    {
        var map = new Dictionary<string, Dictionary<char, SnrSample>>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in projectFiles)
        {
            if (string.IsNullOrWhiteSpace(file.NightFolderPath) || map.ContainsKey(file.NightFolderPath))
            {
                continue;
            }

            map[file.NightFolderPath] = LoadNightFilterSnr(file.NightFolderPath);
        }

        return map;
    }

    private static Dictionary<char, SnrSample> LoadNightFilterSnr(string nightFolderPath)
    {
        var result = new Dictionary<char, SnrSample>();
        var lightFolderPath = Path.Combine(nightFolderPath, "LIGHT");
        var snrFilePath = Path.Combine(lightFolderPath, ApexAstroSnrFileName);
        if (!File.Exists(snrFilePath))
        {
            return result;
        }

        try
        {
            var json = File.ReadAllText(snrFilePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return result;
            }

            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            if (!TryGetPropertyCaseInsensitive(document.RootElement, "FilterSummaries", out var filtersElement)
                || filtersElement.ValueKind != JsonValueKind.Array)
            {
                if (!TryGetPropertyCaseInsensitive(document.RootElement, "filters", out filtersElement)
                    || filtersElement.ValueKind != JsonValueKind.Array)
                {
                    return result;
                }
            }

            foreach (var filterElement in filtersElement.EnumerateArray())
            {
                if (filterElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (!TryGetJsonString(filterElement, "filterName", out var filterName) ||
                    string.IsNullOrWhiteSpace(filterName) ||
                    !TryParseSnrFilter(filterName, out var filterKey) ||
                    !TryGetJsonDouble(filterElement, "meanTemporalSnr", out var meanTemporalSnr))
                {
                    continue;
                }

                var frameCount = TryGetJsonInt(filterElement, "frameCount", out var parsedFrameCount)
                    ? Math.Max(0, parsedFrameCount)
                    : 0;

                double? integrationMinutes = null;
                if (TryGetJsonDouble(filterElement, "integrationMinutes", out var parsedIntegrationMinutes))
                {
                    integrationMinutes = Math.Max(0, parsedIntegrationMinutes);
                }

                result[filterKey] = new SnrSample(meanTemporalSnr, frameCount, integrationMinutes);
            }
        }
        catch (IOException)
        {
            return new Dictionary<char, SnrSample>();
        }
        catch (UnauthorizedAccessException)
        {
            return new Dictionary<char, SnrSample>();
        }
        catch (JsonException)
        {
            return new Dictionary<char, SnrSample>();
        }

        return result;
    }

    private static bool TryGetNightFilterSnr(
        IReadOnlyDictionary<string, Dictionary<char, SnrSample>> nightFilterSnrByPath,
        string nightFolderPath,
        char filter,
        out SnrSample sample)
    {
        sample = null!;

        if (!nightFilterSnrByPath.TryGetValue(nightFolderPath, out var nightSnr))
        {
            return false;
        }

        if (!nightSnr.TryGetValue(filter, out var foundSample))
        {
            return false;
        }

        sample = foundSample;
        return true;
    }

    private static bool TryGetAggregateSnr(
        IReadOnlyDictionary<char, List<SnrSample>> projectFilterSnrSamples,
        char filter,
        int requiredSubordinateCount,
        out double aggregateSnr)
    {
        aggregateSnr = 0;

        if (requiredSubordinateCount <= 0)
        {
            return false;
        }

        if (!projectFilterSnrSamples.TryGetValue(filter, out var samples) || samples.Count == 0)
        {
            return false;
        }

        // If any subordinate filter row is missing SNR, the aggregate is considered unavailable.
        if (samples.Count < requiredSubordinateCount)
        {
            return false;
        }

        var validSnrValues = samples
            .Select(s => s.MeanTemporalSnr)
            .Where(snr => !double.IsNaN(snr) && !double.IsInfinity(snr) && snr >= 0)
            .ToList();

        if (validSnrValues.Count < requiredSubordinateCount)
        {
            return false;
        }

        var sumOfSquares = validSnrValues.Sum(snr => snr * snr);
        aggregateSnr = Math.Sqrt(sumOfSquares);
        return true;
    }

    private static bool TryGetJsonString(JsonElement element, string propertyName, out string? value)
    {
        value = null;
        if (!TryGetPropertyCaseInsensitive(element, propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = property.GetString();
        return true;
    }

    private static bool TryGetJsonDouble(JsonElement element, string propertyName, out double value)
    {
        value = 0;
        if (!TryGetPropertyCaseInsensitive(element, propertyName, out var property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.Number)
        {
            return property.TryGetDouble(out value);
        }

        if (property.ValueKind == JsonValueKind.String)
        {
            var text = property.GetString();
            return double.TryParse(text, out value);
        }

        return false;
    }

    private static bool TryGetJsonInt(JsonElement element, string propertyName, out int value)
    {
        value = 0;
        if (!TryGetPropertyCaseInsensitive(element, propertyName, out var property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.Number)
        {
            return property.TryGetInt32(out value);
        }

        if (property.ValueKind == JsonValueKind.String)
        {
            var text = property.GetString();
            return int.TryParse(text, out value);
        }

        return false;
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement element, string propertyName, out JsonElement propertyValue)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
            {
                propertyValue = property.Value;
                return true;
            }
        }

        propertyValue = default;
        return false;
    }

    private static bool TryParseSnrFilter(string filterName, out char filter)
    {
        filter = default;
        var normalized = filterName.Trim().ToUpperInvariant();

        if (string.IsNullOrWhiteSpace(normalized))
        {
            return false;
        }

        if (normalized.Length == 1 && normalized[0] is 'L' or 'R' or 'G' or 'B' or 'S' or 'H' or 'O')
        {
            filter = normalized[0];
            return true;
        }

        return normalized switch
        {
            "RED" => ReturnFilter('R', out filter),
            "GREEN" => ReturnFilter('G', out filter),
            "BLUE" => ReturnFilter('B', out filter),
            "LUMINANCE" => ReturnFilter('L', out filter),
            "LUM" => ReturnFilter('L', out filter),
            "SII" => ReturnFilter('S', out filter),
            "S2" => ReturnFilter('S', out filter),
            "HA" => ReturnFilter('H', out filter),
            "HALPHA" => ReturnFilter('H', out filter),
            "HYDROGEN" => ReturnFilter('H', out filter),
            "OIII" => ReturnFilter('O', out filter),
            "O3" => ReturnFilter('O', out filter),
            _ => false
        };
    }

    private static bool ReturnFilter(char value, out char filter)
    {
        filter = value;
        return true;
    }

    private sealed record OutOfDateSnrFolder(string LightDirectoryPath, string Reason);

    private sealed record SnrSample(double MeanTemporalSnr, int FrameCount, double? IntegrationMinutes);

    private static bool IsNightReviewed(string nightFolderPath)
    {
        foreach (var markerPath in GetReviewMarkerPathsInOrder(nightFolderPath))
        {
            if (TryGetReviewedValue(markerPath, out var reviewed))
            {
                return reviewed;
            }
        }

        return false;
    }

    private void ToggleNightReview(string? nightFolderPath)
    {
        if (string.IsNullOrWhiteSpace(nightFolderPath))
        {
            StatusMessage = "Night folder path is missing.";
            return;
        }

        var normalizedNightFolderPath = Path.GetFullPath(nightFolderPath);
        if (!Directory.Exists(normalizedNightFolderPath))
        {
            StatusMessage = $"Night folder not found: {normalizedNightFolderPath}";
            return;
        }

        var markerPath = ResolveReviewMarkerPath(normalizedNightFolderPath);
        var currentReviewedValue = TryGetReviewedValue(markerPath, out var reviewedValueFromFile)
            ? reviewedValueFromFile
            : false;
        var newReviewedValue = !currentReviewedValue;

        if (!TryWriteReviewedValue(markerPath, newReviewedValue, out var writeError))
        {
            StatusMessage = $"Could not update review status: {writeError}";
            MessageBox.Show(
                $"Could not update review status for:\n{normalizedNightFolderPath}\n\n{writeError}",
                "Toggle Review Status",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        var persistedReviewedValue = IsNightReviewed(normalizedNightFolderPath);
        BuildTreeStructure();
        StatusMessage = $"Review status updated: {(persistedReviewedValue ? "Reviewed" : "Not Reviewed")} | Marker: {markerPath}";
    }

    private static string ResolveReviewMarkerPath(string nightFolderPath)
    {
        foreach (var markerPath in GetReviewMarkerPathsInOrder(nightFolderPath))
        {
            if (File.Exists(markerPath))
            {
                return markerPath;
            }
        }

        foreach (var frameFolderName in FrameFolderNames)
        {
            var frameFolderPath = Path.Combine(nightFolderPath, frameFolderName);
            if (Directory.Exists(frameFolderPath))
            {
                return Path.Combine(frameFolderPath, ApexAstroReviewedFileName);
            }
        }

        return Path.Combine(nightFolderPath, ApexAstroReviewedFileName);
    }

    private static IEnumerable<string> GetReviewMarkerPathsInOrder(string nightFolderPath)
    {
        var markerPaths = new List<string>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var candidateMarkerPaths = FrameFolderNames
            .Select(frameFolderName =>
                Path.Combine(nightFolderPath, frameFolderName, ApexAstroReviewedFileName))
            .Append(Path.Combine(nightFolderPath, ApexAstroReviewedFileName));

        foreach (var candidatePath in candidateMarkerPaths)
        {
            if (seenPaths.Add(candidatePath))
            {
                markerPaths.Add(candidatePath);
            }
        }

        var parentPath = Path.GetDirectoryName(nightFolderPath);
        if (!string.IsNullOrWhiteSpace(parentPath))
        {
            var parentMarkerPath = Path.Combine(parentPath, ApexAstroReviewedFileName);
            if (seenPaths.Add(parentMarkerPath))
            {
                markerPaths.Add(parentMarkerPath);
            }
        }

        try
        {
            if (Directory.Exists(nightFolderPath))
            {
                foreach (var nestedMarkerPath in Directory.EnumerateFiles(
                             nightFolderPath,
                             ApexAstroReviewedFileName,
                             SearchOption.AllDirectories))
                {
                    if (seenPaths.Add(nestedMarkerPath))
                    {
                        markerPaths.Add(nestedMarkerPath);
                    }
                }
            }
        }
        catch (IOException)
        {
            // Ignore recursive scan failures and continue with direct candidates.
        }
        catch (UnauthorizedAccessException)
        {
            // Ignore recursive scan failures and continue with direct candidates.
        }

        return markerPaths;
    }

    private static bool TryWriteReviewedValue(string markerPath, bool reviewed, out string error)
    {
        error = string.Empty;

        try
        {
            if (!reviewed)
            {
                if (File.Exists(markerPath))
                {
                    File.Delete(markerPath);
                }

                return true;
            }

            JsonObject root;

            if (File.Exists(markerPath))
            {
                var content = File.ReadAllText(markerPath);
                if (!string.IsNullOrWhiteSpace(content))
                {
                    var parsedNode = JsonNode.Parse(content);
                    root = parsedNode as JsonObject ?? new JsonObject();
                }
                else
                {
                    root = new JsonObject();
                }
            }
            else
            {
                root = new JsonObject();
            }

            var reviewedPropertyName = root
                .Select(property => property.Key)
                .FirstOrDefault(name => name.Equals("Reviewed", StringComparison.OrdinalIgnoreCase))
                ?? "Reviewed";
            var reviewedUtcPropertyName = root
                .Select(property => property.Key)
                .FirstOrDefault(name => name.Equals("ReviewedUtc", StringComparison.OrdinalIgnoreCase))
                ?? "ReviewedUtc";

            root[reviewedPropertyName] = reviewed;
            root[reviewedUtcPropertyName] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            var markerDirectoryPath = Path.GetDirectoryName(markerPath);
            if (!string.IsNullOrWhiteSpace(markerDirectoryPath))
            {
                Directory.CreateDirectory(markerDirectoryPath);
            }

            var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(markerPath, json);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryGetReviewedValue(string markerPath, out bool reviewed)
    {
        reviewed = false;

        if (!File.Exists(markerPath))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(markerPath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!property.Name.Equals("Reviewed", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (property.Value.ValueKind == JsonValueKind.True)
                {
                    reviewed = true;
                    return true;
                }

                if (property.Value.ValueKind == JsonValueKind.False)
                {
                    reviewed = false;
                    return true;
                }

                if (property.Value.ValueKind == JsonValueKind.String
                    && bool.TryParse(property.Value.GetString(), out var parsed))
                {
                    reviewed = parsed;
                    return true;
                }

                return false;
            }

            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Resolves a project or night folder that ApexAstro can open.
    /// </summary>
    public static bool TryResolveApexAstroLaunchPath(
        string? targetPath,
        out string? launchPath,
        out string error)
    {
        launchPath = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(targetPath))
        {
            error = "Path is missing.";
            return false;
        }

        var normalizedPath = Path.GetFullPath(targetPath);
        if (!Directory.Exists(normalizedPath))
        {
            error = $"Folder not found: {normalizedPath}";
            return false;
        }

        if (Directory.Exists(Path.Combine(normalizedPath, "Data")))
        {
            launchPath = normalizedPath;
            return true;
        }

        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(normalizedPath));
        if (FrameFolderNames.Contains(folderName, StringComparer.OrdinalIgnoreCase))
        {
            launchPath = normalizedPath;
            return true;
        }

        if (FrameFolderNames.Any(frameFolderName =>
            Directory.Exists(Path.Combine(normalizedPath, frameFolderName))))
        {
            launchPath = normalizedPath;
            return true;
        }

        error = $"Expected a project folder (contains Data) or night folder (contains LIGHT, DARK, BIAS, or FLAT): {normalizedPath}";
        return false;
    }

    private void OpenNightInApexAstro(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            StatusMessage = "Path is missing.";
            return;
        }

        if (!TryResolveApexAstroLaunchPath(targetPath, out var launchPath, out var error))
        {
            StatusMessage = error;
            return;
        }

        var normalizedLaunchPath = Path.TrimEndingDirectorySeparator(launchPath!) + Path.DirectorySeparatorChar;

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "ApexAstro.exe",
                WorkingDirectory = launchPath,
                UseShellExecute = true
            };
            startInfo.ArgumentList.Add(normalizedLaunchPath);
            Process.Start(startInfo);
            StatusMessage = $"Opened in ApexAstro: {normalizedLaunchPath}";
            return;
        }
        catch
        {
            // Try non-extension executable name as a fallback.
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "ApexAstro",
                WorkingDirectory = launchPath,
                UseShellExecute = true
            };
            startInfo.ArgumentList.Add(normalizedLaunchPath);
            Process.Start(startInfo);
            StatusMessage = $"Opened in ApexAstro: {normalizedLaunchPath}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open ApexAstro: {ex.Message}";
        }
    }

    private void OpenFolderInExplorer(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            StatusMessage = "Path is missing.";
            return;
        }

        var normalizedPath = Path.GetFullPath(targetPath);
        if (!Directory.Exists(normalizedPath))
        {
            StatusMessage = $"Folder not found: {normalizedPath}";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = normalizedPath,
                UseShellExecute = true
            });
            StatusMessage = $"Opened in Explorer: {normalizedPath}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open Explorer: {ex.Message}";
        }
    }
}
