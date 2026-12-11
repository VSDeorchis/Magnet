using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Magnet.Models;
using Magnet.Services;

namespace Magnet;

public partial class MainWindow : Window
{
    private readonly NetworkService _network;
    private readonly MainViewModel _viewModel;
    private readonly AppBarDock _appBarDock;
    private readonly UpdateService _updateService;
    private bool _isDockResizing;
    private bool _redockAfterMinimize;
    private double _dockResizeStartCursorX;
    private double _dockResizeStartWidth;
    private double _dockResizeMaxWidth;

    public MainWindow()
    {
        InitializeComponent();

        var preferences = PreferencesStore.Load();
        if (string.IsNullOrWhiteSpace(preferences.DisplayName))
        {
            preferences.DisplayName = UserPreferences.DefaultDisplayName;
        }

        StartupLaunchService.Apply(preferences.StartWithWindows);

        _network = new NetworkService(SynchronizationContext.Current, preferences.DisplayName, preferences.ShowMriTechFeatures);
        _viewModel = new MainViewModel(_network, preferences);
        _appBarDock = new AppBarDock(this);
        _updateService = new UpdateService(ApplicationInfo.CurrentVersion);
        DataContext = _viewModel;

        _updateService.UpdateReady += (_, args) => Dispatcher.BeginInvoke(() =>
            _viewModel.AddMessage(ChatMessageModel.System(
                $"Magnet {args.Version} has been downloaded and will install automatically when Magnet closes.")));
        _viewModel.EmojiInsertRequested += (_, emoji) => InsertEmojiAtCaret(emoji);
        _viewModel.ScrollToEndRequested += (_, _) => ScrollMessagesToEnd();
        _viewModel.QuickMessageReceived += (_, _) => FlashWindow();
        _viewModel.ScanEtaPromptRequested += async (_, _) => await PromptForScanEtaAsync();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
            {
                if (_appBarDock.IsDocked)
                {
                    _redockAfterMinimize = true;
                    _appBarDock.Suspend();
                }
            }
            else if (_redockAfterMinimize)
            {
                _redockAfterMinimize = false;
                ScheduleRedockAfterRestore();
            }
        };

        Loaded += async (_, _) =>
        {
            FitWindowToWorkArea();
            if (preferences.DockToScreenRight)
            {
                _appBarDock.Dock();
            }

            PromptForDisplayNameIfNeeded();

            try
            {
                _updateService.Start();
            }
            catch
            {
                // Updates are optional; messaging must still start if update metadata is unavailable.
            }

            try
            {
                await _viewModel.StartAsync();
            }
            catch (Exception ex)
            {
                _viewModel.AddMessage(ChatMessageModel.System($"Magnet networking could not start: {ex.Message}"));
            }
        };

        Closed += (_, _) =>
        {
            try
            {
                _updateService.TryInstallStagedUpdateAndRestart();
            }
            catch
            {
                // A failed update must not prevent Magnet from closing normally.
            }

            _updateService.Dispose();
            _appBarDock.Dispose();
            _network.Dispose();
        };
    }

    private void ScheduleRedockAfterRestore()
    {
        var timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(200)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (WindowState != WindowState.Minimized && _viewModel.Preferences.DockToScreenRight)
            {
                _appBarDock.Dock();
            }
        };
        timer.Start();
    }

    private void FitWindowToWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        if (workArea.Height < MinHeight)
        {
            MinHeight = Math.Max(1, workArea.Height);
        }

        if (workArea.Width < MinWidth)
        {
            MinWidth = Math.Max(1, workArea.Width);
        }

        if (Width > workArea.Width)
        {
            Width = Math.Max(MinWidth, workArea.Width);
        }

        if (Height > workArea.Height)
        {
            Height = Math.Max(MinHeight, workArea.Height);
        }

        Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
        Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && !_appBarDock.IsDocked)
        {
            DragMove();
        }
    }

    private void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        MenuButton.ContextMenu.PlacementTarget = MenuButton;
        MenuButton.ContextMenu.IsOpen = true;
    }

    private async void CheckUpdatesMenuItem_Click(object sender, RoutedEventArgs e)
    {
        string message;
        try
        {
            var result = await _updateService.CheckForUpdatesAsync(force: true, announce: false);
            message = result.Status switch
            {
                UpdateCheckStatus.UpdateStaged =>
                    $"Magnet {result.Version} has been downloaded and will install automatically when Magnet closes.",
                UpdateCheckStatus.UpdateAlreadyStaged =>
                    $"Magnet {result.Version} is already downloaded and will install automatically when Magnet closes.",
                UpdateCheckStatus.UpToDate =>
                    $"Magnet is up to date (version {ApplicationInfo.DisplayVersion}).",
                UpdateCheckStatus.CheckInProgress =>
                    "Magnet is already checking for updates.",
                _ =>
                    "Magnet could not check for updates right now. Check the network connection and try again later."
            };
        }
        catch
        {
            message = "Magnet could not check for updates right now. Check the network connection and try again later.";
        }

        _viewModel.AddMessage(ChatMessageModel.System(message));
        ScrollMessagesToEnd();
    }

    private void AboutMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var window = new AboutWindow
        {
            Owner = this
        };
        window.ShowDialog();
    }

    private async Task PromptForScanEtaAsync()
    {
        var prompt = new EtaPromptWindow
        {
            Owner = this
        };

        if (prompt.ShowDialog() == true)
        {
            await _viewModel.SendScanEtaAsync(prompt.EtaMinutes);
        }
    }

    private void PreferencesButton_Click(object sender, RoutedEventArgs e)
    {
        var current = _viewModel.Preferences;
        var editable = current.Copy();

        var window = new PreferencesWindow(editable)
        {
            Owner = this
        };

        if (window.ShowDialog() == true)
        {
            var saved = _viewModel.ApplyPreferences(window.Preferences, applyStartupRegistration: true);
            if (window.Preferences.DockToScreenRight)
            {
                _appBarDock.Dock();
            }
            else
            {
                _appBarDock.Undock();
            }

            if (!saved)
            {
                MessageBox.Show(
                    this,
                    "Your preferences were applied for this session, but Windows would not let Magnet save them for future launches.",
                    "Magnet",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
    }

    private void PromptForDisplayNameIfNeeded()
    {
        var current = _viewModel.Preferences;
        if (current.HasCompletedDisplayNamePrompt)
        {
            return;
        }

        var prompt = new DisplayNamePromptWindow(current.DisplayName)
        {
            Owner = this
        };
        var result = prompt.ShowDialog();
        if (result != true)
        {
            return;
        }

        var updated = current.Copy();
        updated.HasCompletedDisplayNamePrompt = true;
        updated.DisplayName = prompt.DisplayName;

        var saved = _viewModel.ApplyPreferences(updated);
        if (!saved)
        {
            MessageBox.Show(
                this,
                "Your display name was applied for this session, but Windows would not let Magnet save it for future launches.",
                "Magnet",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void DockResizeHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_appBarDock.IsDocked)
        {
            return;
        }

        _isDockResizing = true;
        _dockResizeStartCursorX = GetCursorXInDips();
        _dockResizeStartWidth = Width;
        _dockResizeMaxWidth = Math.Max(MinWidth, SystemParameters.WorkArea.Width + Width);
        DockResizeHandle.CaptureMouse();
        e.Handled = true;
    }

    private void DockResizeHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDockResizing)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDockResize();
            return;
        }

        var cursorDelta = GetCursorXInDips() - _dockResizeStartCursorX;
        var width = Math.Clamp(
            _dockResizeStartWidth - cursorDelta,
            MinWidth,
            Math.Max(MinWidth, _dockResizeMaxWidth));
        if (Math.Abs(Width - width) > 0.5)
        {
            Width = width;
        }

        e.Handled = true;
    }

    private void DockResizeHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDockResizing)
        {
            EndDockResize();
            e.Handled = true;
        }
    }

    private void DockResizeHandle_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _isDockResizing = false;
    }

    private void EndDockResize()
    {
        _isDockResizing = false;
        if (DockResizeHandle.IsMouseCaptured)
        {
            DockResizeHandle.ReleaseMouseCapture();
        }
    }

    private double GetCursorXInDips()
    {
        GetCursorPos(out var point);
        var dpi = VisualTreeHelper.GetDpi(this);
        return point.X / dpi.DpiScaleX;
    }

    private void MessageInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            _viewModel.SendMessageCommand.Execute(null);
        }
    }

    private void InsertEmojiAtCaret(string emoji)
    {
        var caretIndex = MessageInput.CaretIndex;
        MessageInput.Text = MessageInput.Text.Insert(caretIndex, emoji);
        MessageInput.CaretIndex = caretIndex + emoji.Length;
        MessageInput.Focus();
    }

    private void ScrollMessagesToEnd()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (MessagesList.Items.Count > 0)
            {
                MessagesList.ScrollIntoView(MessagesList.Items[^1]);
            }
        });
    }

    private void FlashWindow()
    {
        var flashInfo = new FLASHWINFO
        {
            cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
            hwnd = new WindowInteropHelper(this).Handle,
            dwFlags = FLASHW_ALL | FLASHW_TIMERNOFG,
            uCount = 5,
            dwTimeout = 0
        };

        FlashWindowEx(ref flashInfo);
    }

    private const uint FLASHW_ALL = 3;
    private const uint FLASHW_TIMERNOFG = 12;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FLASHWINFO flashInfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }
}
