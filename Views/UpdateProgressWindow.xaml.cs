using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using AstroDashboard.Services;
using System.Windows;

namespace AstroDashboard.Views;

public partial class UpdateProgressWindow : Window
{
    private bool _isCompleted;
    private bool _isAwaitingProceed;
    private TaskCompletionSource<bool>? _proceedTaskCompletionSource;
    private readonly ObservableCollection<CopyPreviewRow> _previewRows = [];
    private int _skippedFolders;
    private bool _hasUnknownMeasurements;

    public event EventHandler? CancelRequested;

    public UpdateProgressWindow()
    {
        InitializeComponent();
        ProceedButton.Visibility = Visibility.Collapsed;
        SelectAllButton.Visibility = Visibility.Collapsed;
        SelectNoneButton.Visibility = Visibility.Collapsed;
        PreviewListView.ItemsSource = _previewRows;
    }

    public void ShowCalculating()
    {
        _isAwaitingProceed = false;
        UpdateProgressBar.Value = 0;
        ProceedButton.Visibility = Visibility.Collapsed;
        SelectAllButton.Visibility = Visibility.Collapsed;
        SelectNoneButton.Visibility = Visibility.Collapsed;
        ActionButton.Content = "Cancel";
        ActionButton.IsEnabled = true;
        TargetTextBlock.Text = "Preparing update...";
        StatusTextBlock.Text = "Calculating files and total size...";
        TimeRemainingTextBlock.Text = "Time remaining: calculating...";
        CurrentFolderTextBlock.Text = "Current folder:";
        CurrentFileTextBlock.Text = "  Current file:";
        _previewRows.Clear();
    }

    public void ShowPreview(
        IReadOnlyList<CopyPreviewItem> items,
        int skippedFolders,
        bool hasUnknownMeasurements)
    {
        _isAwaitingProceed = true;
        _skippedFolders = skippedFolders;
        _hasUnknownMeasurements = hasUnknownMeasurements;
        UpdateProgressBar.Value = 0;
        ProceedButton.Visibility = Visibility.Visible;
        ProceedButton.IsEnabled = true;
        SelectAllButton.Visibility = Visibility.Visible;
        SelectNoneButton.Visibility = Visibility.Visible;
        ActionButton.Content = "Cancel";
        ActionButton.IsEnabled = true;
        TimeRemainingTextBlock.Text = "Time remaining will be estimated after copying starts.";
        _previewRows.Clear();

        foreach (var item in items)
        {
            var row = new CopyPreviewRow(item.Candidate, item.FileCount, item.TotalBytes);
            row.PropertyChanged += PreviewRow_PropertyChanged;
            _previewRows.Add(row);
        }

        RefreshPreviewSummary();

        _proceedTaskCompletionSource = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public Task<bool> WaitForProceedAsync()
    {
        return _proceedTaskCompletionSource?.Task ?? Task.FromResult(false);
    }

    public IReadOnlyList<CopyCandidate> GetSelectedCandidates()
    {
        return _previewRows
            .Where(row => row.IsSelected)
            .Select(row => row.Candidate)
            .ToList();
    }

    public void UpdateProgress(
        string targetName,
        int completedFiles,
        int totalFiles,
        int completedFolders,
        int totalFolders,
        int copiedFolders,
        int skippedFolders,
        int errorCount,
        TimeSpan elapsed,
        string status,
        string currentFile)
    {
        _isAwaitingProceed = false;
        ProceedButton.Visibility = Visibility.Collapsed;
        SelectAllButton.Visibility = Visibility.Collapsed;
        SelectNoneButton.Visibility = Visibility.Collapsed;

        var percent = totalFiles > 0
            ? completedFiles * 100.0 / totalFiles
            : 100.0;

        TargetTextBlock.Text = targetName;
        UpdateProgressBar.Value = percent;
        StatusTextBlock.Text = $"{status}  |  Folders: {completedFolders}/{totalFolders}  |  Errors: {errorCount}";

        CurrentFolderTextBlock.Text = string.IsNullOrWhiteSpace(currentFile)
            ? "Current folder:"
            : $"Current folder: {GetFriendlyFolderPath(currentFile)}";
        CurrentFileTextBlock.Text = string.IsNullOrWhiteSpace(currentFile)
            ? "  Current file:"
            : $"  Current file: {Path.GetFileName(currentFile)}";

        if (completedFiles > 0 && completedFiles < totalFiles)
        {
            var averageSeconds = elapsed.TotalSeconds / completedFiles;
            var remainingSeconds = averageSeconds * (totalFiles - completedFiles);
            var remaining = TimeSpan.FromSeconds(Math.Max(0, remainingSeconds));
            TimeRemainingTextBlock.Text = $"Time remaining: {FormatDuration(remaining)}";
        }
        else if (completedFiles >= totalFiles && totalFiles > 0)
        {
            TimeRemainingTextBlock.Text = "Time remaining: complete";
        }
        else
        {
            TimeRemainingTextBlock.Text = "Time remaining: calculating...";
        }
    }

    public void MarkCompleted()
    {
        _isCompleted = true;
        _isAwaitingProceed = false;
        ProceedButton.Visibility = Visibility.Collapsed;
        SelectAllButton.Visibility = Visibility.Collapsed;
        SelectNoneButton.Visibility = Visibility.Collapsed;
        ActionButton.IsEnabled = true;
        ActionButton.Content = "Close";
        UpdateProgressBar.Value = 100;
        CurrentFolderTextBlock.Text = "Current folder:";
        CurrentFileTextBlock.Text = "  Current file:";
    }

    public void MarkCancelling()
    {
        if (_isCompleted)
        {
            return;
        }

        ActionButton.IsEnabled = false;
        ActionButton.Content = "Cancelling...";
    }

    public void SetCompletedSummary(
        bool wasCancelled,
        int copiedFolders,
        int skippedFolders,
        int errorCount,
        IReadOnlyList<string> errors)
    {
        TargetTextBlock.Text = wasCancelled ? "Update cancelled" : "Update complete";
        StatusTextBlock.Text =
            $"Copied: {copiedFolders}  |  Skipped: {skippedFolders}  |  Errors: {errorCount}";

        if (errorCount > 0)
        {
            TimeRemainingTextBlock.Text = wasCancelled ? "Cancelled before all copies completed." : "Completed with errors.";
        }
        else
        {
            TimeRemainingTextBlock.Text = wasCancelled
                ? "No more folders will be copied."
                : "Time remaining: complete";
        }
        CurrentFolderTextBlock.Text = "Current folder:";
        CurrentFileTextBlock.Text = "  Current file:";
    }

    private void PreviewRow_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CopyPreviewRow.IsSelected))
        {
            RefreshPreviewSummary();
        }
    }

    private void RefreshPreviewSummary()
    {
        var selectedRows = _previewRows.Where(row => row.IsSelected).ToList();
        var totalFolders = selectedRows.Count;
        var totalFiles = selectedRows.Sum(row => row.FileCount ?? 0);
        var totalBytes = selectedRows.Sum(row => row.TotalBytes ?? 0L);
        var selectedHasUnknown = _hasUnknownMeasurements || selectedRows.Any(row => !row.FileCount.HasValue || !row.TotalBytes.HasValue);

        TargetTextBlock.Text = selectedHasUnknown
            ? $"Ready to copy {totalFolders} folder(s) ({FormatFileSize(totalBytes)}+)"
            : $"Ready to copy {totalFolders} folder(s) ({FormatFileSize(totalBytes)})";
        StatusTextBlock.Text = $"Will copy {totalFiles} file(s). Existing destination folders to skip: {_skippedFolders}.";
        ProceedButton.IsEnabled = totalFolders > 0;
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
        {
            return duration.ToString(@"h\hmm\mss\s", CultureInfo.InvariantCulture);
        }

        if (duration.TotalMinutes >= 1)
        {
            return duration.ToString(@"m\mss\s", CultureInfo.InvariantCulture);
        }

        return $"{Math.Max(0, (int)Math.Ceiling(duration.TotalSeconds))}s";
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 B";
        }

        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        var value = (double)bytes;
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return $"{value:0.##} {units[unitIndex]}";
    }

    private static string GetFriendlyFolderPath(string fullPath)
    {
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            return string.Empty;
        }

        var relativeSegments = new List<string>();
        var directoryInfo = new DirectoryInfo(directory);
        while (directoryInfo != null && relativeSegments.Count < 4)
        {
            relativeSegments.Add(directoryInfo.Name);
            directoryInfo = directoryInfo.Parent;
        }

        relativeSegments.Reverse();
        return string.Join("\\", relativeSegments);
    }

    private void ActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isAwaitingProceed)
        {
            _proceedTaskCompletionSource?.TrySetResult(false);
            Close();
            return;
        }

        if (_isCompleted)
        {
            Close();
            return;
        }

        CancelRequested?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isAwaitingProceed)
        {
            _proceedTaskCompletionSource?.TrySetResult(false);
            base.OnClosing(e);
            return;
        }

        if (_isCompleted)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        CancelRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ProceedButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isAwaitingProceed)
        {
            return;
        }

        ProceedButton.IsEnabled = false;
        ActionButton.IsEnabled = true;
        _proceedTaskCompletionSource?.TrySetResult(true);
    }

    private void SelectAllButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _previewRows)
        {
            row.IsSelected = true;
        }
        RefreshPreviewSummary();
    }

    private void SelectNoneButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _previewRows)
        {
            row.IsSelected = false;
        }
        RefreshPreviewSummary();
    }
}

/// <summary>
/// Represents one selectable copy row in the Update preview grid.
/// </summary>
public sealed class CopyPreviewRow : INotifyPropertyChanged
{
    private bool _isSelected;

    public CopyCandidate Candidate { get; }
    public int? FileCount { get; }
    public long? TotalBytes { get; }
    public string FileCountDisplay => FileCount.HasValue
        ? FileCount.Value.ToString(CultureInfo.InvariantCulture)
        : "?";
    public string SourceSummary => Candidate.SourceSummary;
    public string DestinationSummary => Candidate.DestinationSummary;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public CopyPreviewRow(CopyCandidate candidate, int? fileCount, long? totalBytes)
    {
        Candidate = candidate;
        FileCount = fileCount;
        TotalBytes = totalBytes;
        _isSelected = true;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
