using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using AstroDashboard.Services;

namespace AstroDashboard.Views;

public partial class SettingsDialog : Window
{
    private readonly ObservableCollection<string> _storageDirectories;
    private readonly ObservableCollection<DirectoryMapping> _directoryMappings;

    public IReadOnlyList<string> StorageDirectories => _storageDirectories.ToArray();
    public IReadOnlyList<DirectoryMapping> DirectoryMappings => _directoryMappings.ToArray();
    public bool CheckForUpdatesAtStartup => CheckForUpdatesAtStartupCheckBox.IsChecked == true;
    public bool IsDarkModeEnabled => DarkModeCheckBox.IsChecked == true;

    public SettingsDialog(
        IEnumerable<string> storageDirectories,
        IEnumerable<DirectoryMapping>? directoryMappings = null,
        bool checkForUpdatesAtStartup = true,
        bool isDarkModeEnabled = false)
    {
        InitializeComponent();

        _storageDirectories = new ObservableCollection<string>(
            storageDirectories
                .Where(Directory.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase));
        StorageListBox.ItemsSource = _storageDirectories;
        _directoryMappings = new ObservableCollection<DirectoryMapping>(
            (directoryMappings ?? Array.Empty<DirectoryMapping>())
                .Where(mapping =>
                    !string.IsNullOrWhiteSpace(mapping.SourceRoot) &&
                    !string.IsNullOrWhiteSpace(mapping.DestinationRoot)));
        MappingListBox.ItemsSource = _directoryMappings;
        CheckForUpdatesAtStartupCheckBox.IsChecked = checkForUpdatesAtStartup;
        DarkModeCheckBox.IsChecked = isDarkModeEnabled;
    }

    private void AddStorageButton_Click(object sender, RoutedEventArgs e)
    {
        var initialPath = _storageDirectories.FirstOrDefault();
        var selectedPath = FolderDialog.SelectFolder("Select a storage directory", initialPath);
        if (string.IsNullOrWhiteSpace(selectedPath) || !Directory.Exists(selectedPath))
        {
            return;
        }

        var normalizedPath = selectedPath.Trim();
        if (!_storageDirectories.Contains(normalizedPath, StringComparer.OrdinalIgnoreCase))
        {
            _storageDirectories.Add(normalizedPath);
        }
    }

    private void RemoveStorageButton_Click(object sender, RoutedEventArgs e)
    {
        if (StorageListBox.SelectedItem is string selectedPath)
        {
            _storageDirectories.Remove(selectedPath);
        }
    }

    private void AddMappingButton_Click(object sender, RoutedEventArgs e)
    {
        var sourceRoot = FolderDialog.SelectFolder(
            "Select the source capture directory",
            _directoryMappings.FirstOrDefault()?.SourceRoot);
        if (string.IsNullOrWhiteSpace(sourceRoot) || !Directory.Exists(sourceRoot))
        {
            return;
        }

        var destinationRoot = FolderDialog.SelectFolder(
            "Select the destination project directory",
            _directoryMappings.FirstOrDefault()?.DestinationRoot);
        if (string.IsNullOrWhiteSpace(destinationRoot) || !Directory.Exists(destinationRoot))
        {
            return;
        }

        var mapping = new DirectoryMapping
        {
            SourceRoot = sourceRoot.Trim(),
            DestinationRoot = destinationRoot.Trim()
        };

        var alreadyExists = _directoryMappings.Any(existing =>
            string.Equals(existing.SourceRoot, mapping.SourceRoot, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(existing.DestinationRoot, mapping.DestinationRoot, StringComparison.OrdinalIgnoreCase));

        if (!alreadyExists)
        {
            _directoryMappings.Add(mapping);
        }
    }

    private void RemoveMappingButton_Click(object sender, RoutedEventArgs e)
    {
        if (MappingListBox.SelectedItem is DirectoryMapping selectedMapping)
        {
            _directoryMappings.Remove(selectedMapping);
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
