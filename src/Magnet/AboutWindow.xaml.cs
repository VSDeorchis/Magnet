using System.Windows;
using Magnet.Services;

namespace Magnet;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();

        VersionText.Text = $"Version {ApplicationInfo.DisplayVersion}";
        CopyrightText.Text = ApplicationInfo.CopyrightText;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
