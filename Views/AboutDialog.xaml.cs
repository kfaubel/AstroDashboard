using System.Windows;
using AstroDashboard.Services;

namespace AstroDashboard.Views;

public partial class AboutDialog : Window
{
    public event EventHandler? CheckForUpdatesRequested;

    public AboutDialog()
    {
        InitializeComponent();
        VersionTextBlock.Text = $"Version {ReleaseUpdateService.GetCurrentVersion()}";
    }

    private void CheckForUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        CheckForUpdatesRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
