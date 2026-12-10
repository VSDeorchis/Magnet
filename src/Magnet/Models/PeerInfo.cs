using System.Net;

namespace Magnet.Models;

public sealed class PeerInfo
{
    public required string PeerId { get; init; }
    public required string DisplayName { get; init; }
    public string DeviceFingerprint { get; init; } = "";
    public required int TcpPort { get; init; }
    public IPEndPoint? EndPoint { get; init; }
    public bool MriTechEnabled { get; init; }
}
