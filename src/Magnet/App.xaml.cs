using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Magnet.Services;

namespace Magnet;

public partial class App : Application
{
    private const int SwRestore = 9;

    private Mutex? _singleInstanceMutex;
    private bool _ownsSingleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        _singleInstanceMutex = new Mutex(
            initiallyOwned: true,
            name: @"Local\MagnetSingleInstance",
            createdNew: out var createdNew);
        _ownsSingleInstanceMutex = createdNew;

        if (!createdNew)
        {
            TryActivateExistingInstance();
            Shutdown();
            return;
        }

        ThemeManager.Initialize();
        base.OnStartup(e);
        var splash = new SplashWindow();
        splash.Show();
        var window = new MainWindow();
        MainWindow = window;
        splash.CompleteWith(window);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsSingleInstanceMutex)
        {
            try
            {
                _singleInstanceMutex?.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Process shutdown releases the mutex even if ownership was already lost.
            }
        }

        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static void TryActivateExistingInstance()
    {
        using var currentProcess = Process.GetCurrentProcess();
        foreach (var process in Process.GetProcessesByName(currentProcess.ProcessName))
        {
            using (process)
            {
                if (process.Id == currentProcess.Id)
                {
                    continue;
                }

                try
                {
                    var handle = process.MainWindowHandle;
                    if (handle == IntPtr.Zero)
                    {
                        continue;
                    }

                    ShowWindow(handle, SwRestore);
                    SetForegroundWindow(handle);
                    return;
                }
                catch
                {
                    // Activating the existing window is best-effort; the duplicate still exits.
                }
            }
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
