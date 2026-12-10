namespace Magnet.Models;

public sealed class ChatMessageModel : ConversationEntryModel
{
    private string _deliveryStatus = "";
    private string _acknowledgmentStatus = "";
    private bool _canAcknowledge;
    private bool _acknowledged;
    private bool _etaSuperseded;
    private bool _etaDeliveryFailed;

    public required string Id { get; init; }
    public required string SenderId { get; init; }
    public required string SenderName { get; init; }
    public string SenderDeviceFingerprint { get; init; } = "";
    public required string RecipientId { get; init; }
    public string RecipientDeviceFingerprint { get; init; } = "";
    public required string Body { get; init; }
    public required DateTimeOffset SentAt { get; init; }
    public DateTimeOffset? EtaEndsAt { get; init; }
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

    public string EtaCountdownText
    {
        get
        {
            if (EtaEndsAt is null || IsEtaSuperseded || IsEtaDeliveryFailed)
            {
                return "";
            }

            var remainingSeconds = Math.Max(
                0,
                (int)Math.Ceiling((EtaEndsAt.Value - DateTimeOffset.Now).TotalSeconds));
            var minutes = remainingSeconds / 60;
            var seconds = remainingSeconds % 60;
            if (minutes >= 60)
            {
                var hours = minutes / 60;
                minutes %= 60;
                return $"{hours}:{minutes:00}:{seconds:00} remaining";
            }

            return $"{minutes}:{seconds:00} remaining";
        }
    }

    public bool IsEtaSuperseded
    {
        get => _etaSuperseded;
        private set
        {
            if (SetProperty(ref _etaSuperseded, value))
            {
                OnPropertyChanged(nameof(EtaCountdownText));
                OnPropertyChanged(nameof(EtaSupersededText));
                OnPropertyChanged(nameof(QuickTitleText));
            }
        }
    }

    public bool IsEtaDeliveryFailed
    {
        get => _etaDeliveryFailed;
        private set
        {
            if (SetProperty(ref _etaDeliveryFailed, value))
            {
                OnPropertyChanged(nameof(EtaCountdownText));
                OnPropertyChanged(nameof(QuickTitleText));
            }
        }
    }

    public string EtaSupersededText => IsEtaSuperseded ? "Superseded by a newer scan ETA" : "";
    public string QuickTitleText => EtaEndsAt is null
        ? "URGENT MRI WORKFLOW"
        : IsEtaDeliveryFailed
            ? "SCAN ETA NOT DELIVERED"
            : IsEtaSuperseded ? "SCAN ETA SUPERSEDED" : "REMAINING SCAN TIME";
    public string ConversationLabel => IsDirect ? "Direct" : "Everyone";
    public string HeaderText => IsSystemMessage ? "" : $"{SenderName} · {TimestampText}";

    public void RefreshRelativeTimestamp()
    {
        OnPropertyChanged(nameof(RelativeTimestampText));
        OnPropertyChanged(nameof(EtaCountdownText));
    }

    public void MarkEtaSuperseded()
    {
        if (EtaEndsAt is not null)
        {
            IsEtaSuperseded = true;
        }
    }

    public void MarkEtaDeliveryFailed()
    {
        if (EtaEndsAt is not null)
        {
            IsEtaDeliveryFailed = true;
        }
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
        var etaMinutes = message.EtaMinutes.GetValueOrDefault();
        var etaEndsAt = message.Kind == "scanEta" && etaMinutes >= 1 && etaMinutes <= 480
            ? DateTimeOffset.Now.AddMinutes(etaMinutes)
            : (DateTimeOffset?)null;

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
            EtaEndsAt = etaEndsAt,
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
