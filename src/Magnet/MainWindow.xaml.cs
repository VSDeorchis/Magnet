using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Magnet.Models;
using Magnet.Services;

namespace Magnet;

public partial class MainWindow : Window
{
    private readonly NetworkService _network;
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();

        var preferences = PreferencesStore.Load();
        if (string.IsNullOrWhiteSpace(preferences.DisplayName))
        {
            preferences.DisplayName = UserPreferences.DefaultDisplayName;
        }

        _network = new NetworkService(SynchronizationContext.Current, preferences.DisplayName, preferences.ShowMriTechFeatures);
        _viewModel = new MainViewModel(_network, preferences);
        DataContext = _viewModel;

        _viewModel.EmojiInsertRequested += (_, emoji) => InsertEmojiAtCaret(emoji);
        _viewModel.ScrollToEndRequested += (_, _) => ScrollMessagesToEnd();
        _viewModel.QuickMessageReceived += (_, _) => FlashWindow();

        Loaded += async (_, _) =>
        {
            FitWindowToWorkArea();
            try
            {
                await _viewModel.StartAsync();
            }
            catch (Exception ex)
            {
                _viewModel.AddMessage(ChatMessageModel.System($"Magnet networking could not start: {ex.Message}"));
            }
        };

        Closed += (_, _) => _network.Dispose();
    }

    private void FitWindowToWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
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
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void PreferencesButton_Click(object sender, RoutedEventArgs e)
    {
        var current = _viewModel.Preferences;
        var editable = new UserPreferences
        {
            DisplayName = current.DisplayName,
            ShowMriTechFeatures = current.ShowMriTechFeatures,
            AlwaysOnTop = current.AlwaysOnTop,
            PlayAlertSounds = current.PlayAlertSounds
        };

        var window = new PreferencesWindow(editable)
        {
            Owner = this
        };

        if (window.ShowDialog() == true)
        {
            var saved = _viewModel.ApplyPreferences(window.Preferences);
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

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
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
