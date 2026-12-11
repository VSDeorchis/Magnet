using System.Windows.Media;
using Magnet.Services;

namespace Magnet.Models;

public sealed class ChatMessageModel : ConversationEntryModel
{
    private string _deliveryStatus = "";
    private string _acknowledgmentStatus = "";
    private bool _canAcknowledge;
    private bool _acknowledged;

    public required string Id { get; init; }
    public required string SenderId { get; init; }
    public required string SenderName { get; init; }
    public string SenderDeviceFingerprint { get; init; } = "";
    public required string RecipientId { get; init; }
    public string RecipientDeviceFingerprint { get; init; } = "";
    public required string Body { get; init; }
    public required DateTimeOffset SentAt { get; init; }
    public bool IsMine { get; init; }
    public bool IsDirect { get; init; }
    public bool IsQuickAction { get; init; }
    public bool RequiresAcknowledgment { get; init; }
    public bool IsSystemMessage { get; init; }
    public int ExpectedAcknowledgments { get; set; }
    public HashSet<string> ExpectedAcknowledgmentIds { get; } = [];
    public List<string> AcknowledgedBy { get; } = [];
    public HashSet<string> AcknowledgedByIds { get; } = [];

    public string TimestampText => SentAt.ToString("MMM d, yyyy  h:mm tt");
    public string RelativeTimestampText
    {
        get
        {
            var elapsed = DateTimeOffset.Now - SentAt;
            if (elapsed < TimeSpan.FromMinutes(1))
            {
                return "Just now";
            }

            if (elapsed < TimeSpan.FromHours(1))
            {
                var minutes = (int)Math.Floor(elapsed.TotalMinutes);
                return minutes == 1 ? "1 minute ago" : $"{minutes} minutes ago";
            }

            if (elapsed < TimeSpan.FromDays(1))
            {
                var hours = (int)Math.Floor(elapsed.TotalHours);
                return hours == 1 ? "1 hour ago" : $"{hours} hours ago";
            }

            if (elapsed < TimeSpan.FromDays(2))
            {
                return "Yesterday";
            }

            var days = (int)Math.Floor(elapsed.TotalDays);
            return $"{days} days ago";
        }
    }

    public string SenderIdentityKey => !string.IsNullOrWhiteSpace(SenderDeviceFingerprint)
        ? SenderDeviceFingerprint.ToUpperInvariant()
        : SenderId;
    public Brush SenderColorBrush => UserColorService.BrushFor(SenderIdentityKey);
    public Brush SenderBubbleBrush => UserColorService.BubbleBrushFor(SenderIdentityKey);
    public Brush SenderBubbleBorderBrush => UserColorService.BubbleBorderBrushFor(SenderIdentityKey);

    public string QuickTitleText => IsQuickAction ? "URGENT MRI WORKFLOW" : "";
    public string ConversationLabel => IsDirect ? "Direct" : "Everyone";
    public string HeaderText => IsSystemMessage ? "" : $"{SenderName} · {TimestampText}";

    public void RefreshRelativeTimestamp()
    {
        OnPropertyChanged(nameof(RelativeTimestampText));
    }

    public void RefreshUserColor()
    {
        OnPropertyChanged(nameof(SenderColorBrush));
        OnPropertyChanged(nameof(SenderBubbleBrush));
        OnPropertyChanged(nameof(SenderBubbleBorderBrush));
    }

    public string DeliveryStatus
    {
        get => _deliveryStatus;
        set => SetProperty(ref _deliveryStatus, value);
    }

    public string AcknowledgmentStatus
    {
        get => _acknowledgmentStatus;
        set => SetProperty(ref _acknowledgmentStatus, value);
    }

    public bool CanAcknowledge
    {
        get => _canAcknowledge;
        set => SetProperty(ref _canAcknowledge, value);
    }

    public bool Acknowledged
    {
        get => _acknowledged;
        set
        {
            if (SetProperty(ref _acknowledged, value))
            {
                OnPropertyChanged(nameof(AcknowledgmentStateText));
            }
        }
    }

    public string AcknowledgmentStateText => Acknowledged ? "Acknowledged" : "";

    public static ChatMessageModel FromNetwork(ChatMessage message, bool isMine)
    {
        return new ChatMessageModel
        {
            Id = message.Id,
            SenderId = message.SenderId,
            SenderName = message.SenderName,
            SenderDeviceFingerprint = message.SenderDeviceFingerprint,
            RecipientId = message.RecipientId,
            RecipientDeviceFingerprint = message.RecipientDeviceFingerprint,
            Body = message.Body,
            SentAt = message.SentAt.ToLocalTime(),
            IsMine = isMine,
            IsDirect = message.IsDirect,
            IsQuickAction = message.IsQuickAction,
            RequiresAcknowledgment = message.RequiresAcknowledgment,
            CanAcknowledge = message.RequiresAcknowledgment && !isMine
        };
    }

    public static ChatMessageModel System(string body)
    {
        return new ChatMessageModel
        {
            Id = Guid.NewGuid().ToString("N"),
            SenderId = "system",
            SenderName = "Magnet",
            RecipientId = "*",
            Body = body,
            SentAt = DateTimeOffset.Now,
            IsSystemMessage = true
        };
    }
}
