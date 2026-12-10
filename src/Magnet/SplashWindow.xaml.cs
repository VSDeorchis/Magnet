using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Magnet.Services;

namespace Magnet;

public partial class SplashWindow : Window
{
    private static readonly TimeSpan MinimumSplashDuration = TimeSpan.FromMilliseconds(1450);

    public SplashWindow()
    {
        InitializeComponent();
        CopyrightText.Text = ApplicationInfo.CopyrightText;
    }

    public void CompleteWith(Window mainWindow)
    {
        var timer = new DispatcherTimer
        {
            Interval = MinimumSplashDuration
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            mainWindow.Show();
            mainWindow.Activate();

            var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
            fadeOut.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, fadeOut);
        };
        timer.Start();
    }
}
