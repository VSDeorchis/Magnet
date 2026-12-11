using System.Windows.Media;
using Magnet.Services;

namespace Magnet.Models;

public sealed class RosterItem : ObservableObject
{
    private bool _isOnline;
    private bool _isSelected;
    private string _displayName;

    public required string PeerId { get; init; }
    public string DeviceFingerprint { get; init; } = "";
    public bool IsEveryone { get; init; }

    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public bool IsOnline
    {
        get => _isOnline;
        set
        {
            if (SetProperty(ref _isOnline, value))
            {
                OnPropertyChanged(nameof(StatusBrush));
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public Brush StatusBrush => IsEveryone
        ? new SolidColorBrush(Color.FromRgb(37, 99, 235))
        : IsOnline
            ? new SolidColorBrush(Color.FromRgb(34, 197, 94))
            : new SolidColorBrush(Color.FromRgb(156, 163, 175));

    public string UserIdentityKey => !string.IsNullOrWhiteSpace(DeviceFingerprint)
        ? DeviceFingerprint.ToUpperInvariant()
        : PeerId;
    public Brush UserColorBrush => UserColorService.BrushFor(UserIdentityKey);

    public string StatusText => IsEveryone ? "Group" : IsOnline ? "Online" : "Offline";

    public void RefreshUserColor()
    {
        OnPropertyChanged(nameof(UserColorBrush));
    }

    public RosterItem(string displayName)
    {
        _displayName = displayName;
    }
}
