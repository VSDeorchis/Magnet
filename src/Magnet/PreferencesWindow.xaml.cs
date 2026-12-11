using System.Windows;
using Magnet.Models;

namespace Magnet;

public partial class PreferencesWindow : Window
{
    public PreferencesWindow(UserPreferences preferences)
    {
        InitializeComponent();
        Preferences = preferences;

        DisplayNameText.Text = preferences.DisplayName;
        MriFeaturesCheck.IsChecked = preferences.ShowMriTechFeatures;
        AlwaysOnTopCheck.IsChecked = preferences.AlwaysOnTop;
        DockToScreenRightCheck.IsChecked = preferences.DockToScreenRight;
        StartWithWindowsCheck.IsChecked = preferences.StartWithWindows;
        AlertSoundsCheck.IsChecked = preferences.PlayAlertSounds;
    }

    public UserPreferences Preferences { get; }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var displayName = DisplayNameText.Text.Trim();
        if (displayName.Length == 0)
        {
            MessageBox.Show(this, "Enter the display name other office users should see.", "Magnet", MessageBoxButton.OK, MessageBoxImage.Information);
            DisplayNameText.Focus();
            return;
        }

        Preferences.DisplayName = displayName;
        Preferences.ShowMriTechFeatures = MriFeaturesCheck.IsChecked == true;
        Preferences.AlwaysOnTop = AlwaysOnTopCheck.IsChecked == true;
        Preferences.DockToScreenRight = DockToScreenRightCheck.IsChecked == true;
        Preferences.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
        Preferences.PlayAlertSounds = AlertSoundsCheck.IsChecked == true;
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
