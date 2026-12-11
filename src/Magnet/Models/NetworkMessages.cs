using System.Text.Json.Serialization;

namespace Magnet.Models;

public sealed class PresenceAnnouncement
{
    public string Protocol { get; set; } = "Magnet/3";
    public string PeerId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string DeviceFingerprint { get; set; } = "";
    public int TcpPort { get; set; }
    public bool MriTechEnabled { get; set; }
    public long TimestampUnixMs { get; set; }
}

public sealed class HelloMessage
{
    public string Type { get; set; } = "hello";
    public string PeerId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string PeerIdSignature { get; set; } = "";
}

public sealed class IdentityMessage
{
    public string Type { get; set; } = "identity";
    public string PeerId { get; set; } = "";
    public string DisplayName { get; set; } = "";
}

public sealed class ChatMessage
{
    public string Type { get; set; } = "chat";
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SenderId { get; set; } = "";
    public string SenderName { get; set; } = "";
    public string SenderDeviceFingerprint { get; set; } = "";
    public string RecipientId { get; set; } = "*";
    public string RecipientDeviceFingerprint { get; set; } = "";
    public string Body { get; set; } = "";
    public string Kind { get; set; } = "normal";
    public bool RequiresAcknowledgment { get; set; }
    public int? EtaMinutes { get; set; }
    public DateTimeOffset SentAt { get; set; } = DateTimeOffset.Now;

    [JsonIgnore]
    public bool IsDirect => RecipientId != "*";

    [JsonIgnore]
    public bool IsQuickAction => Kind != "normal";
}

public sealed class AckMessage
{
    public string Type { get; set; } = "ack";
    public string MessageId { get; set; } = "";
    public string AcknowledgedById { get; set; } = "";
    public string AcknowledgedByName { get; set; } = "";
    public DateTimeOffset AcknowledgedAt { get; set; } = DateTimeOffset.Now;
}
