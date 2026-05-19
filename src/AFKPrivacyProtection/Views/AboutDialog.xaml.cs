using System.Reflection;
using System.Windows;

namespace AFKPrivacyProtection.Views;

public partial class AboutDialog : Window
{
    public AboutDialog(string logFilePath, Window? owner = null)
    {
        InitializeComponent();
        Owner = owner;

        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Version {version?.ToString(3) ?? "1.0.0"}";

        if (!string.IsNullOrEmpty(logFilePath))
            LogPathText.Text = $"Log: {logFilePath}";
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
