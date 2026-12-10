using System.Windows;
using Magnet.Services;

namespace Magnet;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();

        VersionText.Text = $"Version {ApplicationInfo.DisplayVersion}";
        CopyrightText.Text = $"© {DateTime.Now.Year} Vincent S. DeOrchis, M.D. M.S. FAAN. All rights reserved.";
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
