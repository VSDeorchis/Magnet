using System.Windows;
using System.Windows.Input;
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
            preferences.DisplayName = Environment.UserName;
        }

        _network = new NetworkService(SynchronizationContext.Current, preferences.DisplayName, preferences.ShowMriTechFeatures);
        _viewModel = new MainViewModel(_network, preferences);
        DataContext = _viewModel;

        _viewModel.EmojiInsertRequested += (_, emoji) => InsertEmojiAtCaret(emoji);
        _viewModel.ScrollToEndRequested += (_, _) => ScrollMessagesToEnd();

        Loaded += async (_, _) =>
        {
            try
            {
                await _viewModel.StartAsync();
            }
            catch (Exception ex)
            {
                _viewModel.Messages.Add(ChatMessageModel.System($"Magnet networking could not start: {ex.Message}"));
            }
        };

        Closed += (_, _) => _network.Dispose();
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
            _viewModel.ApplyPreferences(window.Preferences);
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
}
