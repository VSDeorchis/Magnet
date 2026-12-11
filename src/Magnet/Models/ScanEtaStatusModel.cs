using System.Windows.Media;
using Magnet.Services;

namespace Magnet.Models;

public sealed class ScanEtaStatusModel : ObservableObject
{
    private string _senderName = "";
    private string _deliveryStatus = "";

    public required string Id { get; init; }
    public required string SenderId { get; init; }
    public required string SenderName
    {
        get => _senderName;
        set => SetProperty(ref _senderName, value);
    }
    public string SenderDeviceFingerprint { get; init; } = "";
    public required string RecipientId { get; init; }
    public string RecipientDeviceFingerprint { get; init; } = "";
    public required DateTimeOffset SentAt { get; init; }
    public required DateTimeOffset EndsAt { get; init; }
    public bool IsMine { get; init; }

    public string SenderIdentityKey => !string.IsNullOrWhiteSpace(SenderDeviceFingerprint)
        ? SenderDeviceFingerprint.ToUpperInvariant()
        : SenderId;
    public Brush SenderColorBrush => UserColorService.BrushFor(SenderIdentityKey);

    public string CountdownText
    {
        get
        {
            var remainingSeconds = Math.Max(
                0,
                (int)Math.Ceiling((EndsAt - DateTimeOffset.Now).TotalSeconds));
            var minutes = remainingSeconds / 60;
            var seconds = remainingSeconds % 60;
            if (minutes >= 60)
            {
                var hours = minutes / 60;
                minutes %= 60;
                return $"{hours}:{minutes:00}:{seconds:00}";
            }

            return $"{minutes}:{seconds:00}";
        }
    }

    public bool IsExpired => EndsAt <= DateTimeOffset.Now;

    public string DeliveryStatus
    {
        get => _deliveryStatus;
        set => SetProperty(ref _deliveryStatus, value);
    }

    public void RefreshCountdown()
    {
        OnPropertyChanged(nameof(CountdownText));
    }

    public void RefreshUserColor()
    {
        OnPropertyChanged(nameof(SenderColorBrush));
    }

    public static ScanEtaStatusModel? FromNetwork(ChatMessage message, bool isMine, string deliveryStatus = "")
    {
        var etaMinutes = message.EtaMinutes.GetValueOrDefault();
        if (message.Kind != "scanEta" || etaMinutes < 1 || etaMinutes > 480)
        {
            return null;
        }

        return new ScanEtaStatusModel
        {
            Id = message.Id,
            SenderId = message.SenderId,
            SenderName = message.SenderName,
            SenderDeviceFingerprint = message.SenderDeviceFingerprint,
            RecipientId = message.RecipientId,
            RecipientDeviceFingerprint = message.RecipientDeviceFingerprint,
            SentAt = message.SentAt.ToLocalTime(),
            EndsAt = DateTimeOffset.Now.AddMinutes(etaMinutes),
            IsMine = isMine,
            DeliveryStatus = deliveryStatus
        };
    }
}
