using System.Windows;

namespace Magnet;

public partial class EtaPromptWindow : Window
{
    public EtaPromptWindow()
    {
        InitializeComponent();
        MinutesText.Text = "10";
        MinutesText.SelectAll();
        MinutesText.Focus();
    }

    public int EtaMinutes { get; private set; }

    private void SendButton_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(MinutesText.Text, out var minutes) || minutes < 1 || minutes > 480)
        {
            MessageBox.Show(
                this,
                "Enter a whole number of minutes between 1 and 480.",
                "Scan ETA",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        EtaMinutes = minutes;
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
