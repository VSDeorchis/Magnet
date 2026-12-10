using System.Windows;

namespace Magnet;

public partial class DisplayNamePromptWindow : Window
{
    public DisplayNamePromptWindow(string initialDisplayName)
    {
        InitializeComponent();
        DisplayNameText.Text = initialDisplayName;
        Loaded += (_, _) =>
        {
            DisplayNameText.Focus();
            DisplayNameText.SelectAll();
        };
    }

    public string DisplayName => DisplayNameText.Text.Trim();

    private void ContinueButton_Click(object sender, RoutedEventArgs e)
    {
        if (DisplayName.Length == 0)
        {
            MessageBox.Show(this, "Enter the display name other office users should see.", "Magnet", MessageBoxButton.OK, MessageBoxImage.Information);
            DisplayNameText.Focus();
            return;
        }

        DialogResult = true;
    }
}
