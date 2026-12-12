using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using AstroDashboard.Services;

namespace AstroDashboard.Views;

public partial class SettingsDialog : Window
{
    private readonly ObservableCollection<string> _storageDirectories;

    public IReadOnlyList<string> StorageDirectories => _storageDirectories.ToArray();

    public SettingsDialog(IEnumerable<string> storageDirectories)
    {
        InitializeComponent();

        _storageDirectories = new ObservableCollection<string>(
            storageDirectories
                .Where(Directory.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase));
        StorageListBox.ItemsSource = _storageDirectories;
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

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
