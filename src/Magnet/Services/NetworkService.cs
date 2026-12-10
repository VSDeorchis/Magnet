using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Magnet.Models;

namespace Magnet.Services;

public sealed class NetworkService : IDisposable
{
    public const int DiscoveryPort = 47474;
    public const int PreferredTcpPort = 47475;

    private static readonly IPAddress MulticastAddress = IPAddress.Parse("239.255.42.99");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan PresenceInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PeerTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan ConnectRetryInterval = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan UnknownConnectionGrace = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LocalNetworkRefreshInterval = TimeSpan.FromSeconds(30);
    private const int MaxPeerConnections = 32;
    private const int MaxPeerConnectionsPerAddress = 8;
    private const int MaxDiscoveredPeers = 64;
    private const int MaxDiscoveredPeersPerAddress = 8;
    private const int MaxHandshakesPerAddress = 4;
    private const int MaxFramesPerPeerPerSecond = 20;

    private readonly SynchronizationContext? _uiContext;
    private readonly ConcurrentDictionary<string, PeerState> _peers = new();
    private readonly ConcurrentDictionary<string, PeerConnection> _connections = new();
    private readonly object _connectionRegistrationLock = new();
    private readonly object _peerAdmissionLock = new();
    private readonly object _handshakeTrackingLock = new();
    private readonly Dictionary<IPAddress, int> _handshakesByAddress = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _handshakeSlots = new(16, 16);

    private readonly DeviceIdentity _deviceIdentity;
    private readonly DeviceTrustStore _deviceTrustStore;
    private readonly object _localNetworksLock = new();
    private List<(byte[] Address, byte[] Mask)> _localNetworks = GetLocalIPv4Networks();
    private DateTime _localNetworksRefreshedUtc = DateTime.UtcNow;

    private UdpClient? _discoveryClient;
    private TcpListener? _listener;
    private string _displayName;
    private bool _mriTechEnabled;
    private bool _started;

    public NetworkService(
        SynchronizationContext? uiContext,
        string displayName,
        bool mriTechEnabled,
        DeviceIdentity? deviceIdentity = null,
        DeviceTrustStore? deviceTrustStore = null)
    {
        _uiContext = uiContext;
        _displayName = displayName;
        _mriTechEnabled = mriTechEnabled;
        _deviceIdentity = deviceIdentity ?? DeviceIdentity.LoadOrCreatePersistent();
        _deviceTrustStore = deviceTrustStore ?? DeviceTrustStore.LoadDefault();
        PeerId = Guid.NewGuid().ToString("N");
    }

    public string PeerId { get; }
    public string DeviceFingerprint => _deviceIdentity.PublicKeyFingerprint;
    public int ListenPort { get; private set; }

    public event EventHandler<PeerInfo>? PeerDiscovered;
    public event EventHandler<PeerInfo>? PeerChanged;
    public event EventHandler<string>? PeerDeparted;
    public event EventHandler<ChatMessage>? ChatReceived;
    public event EventHandler<AckMessage>? AcknowledgmentReceived;
    public event EventHandler<string>? Diagnostic;

    public async Task StartAsync()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        StartTcpListener();
        StartDiscoveryClient();

        _ = RunAsyncSafely(DiscoveryReceiveLoopAsync);
        _ = RunAsyncSafely(PresenceBroadcastLoopAsync);
        _ = RunAsyncSafely(PeerMaintenanceLoopAsync);
        _ = RunAsyncSafely(AcceptLoopAsync);

        await SendPresenceOnceAsync();
    }

    public void UpdateIdentity(string displayName, bool mriTechEnabled)
    {
        _ = RunAsyncSafely(() => UpdateIdentityAsync(displayName, mriTechEnabled));
    }

    public async Task UpdateIdentityAsync(string displayName, bool mriTechEnabled)
    {
        _displayName = displayName;
        _mriTechEnabled = mriTechEnabled;

        var identityUpdate = new IdentityMessage
        {
            PeerId = PeerId,
            DisplayName = displayName
        };
        foreach (var peerId in _connections.Keys.ToArray())
        {
            await SendToPeerAsync(peerId, identityUpdate);
        }

        await SendPresenceOnceAsync();
    }

    public IReadOnlyList<PeerInfo> GetOnlinePeers()
    {
        return _peers.Values
            .Select(GetPeerSnapshot)
            .Where(peer => peer is not null)
            .Cast<PeerInfo>()
            .OrderBy(peer => peer.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<SendResult> SendChatAsync(ChatMessage message, IReadOnlyCollection<string> targetPeerIds)
    {
        message.SenderDeviceFingerprint = DeviceFingerprint;
        var orderedPeerIds = targetPeerIds.Distinct().ToList();
        var results = await Task.WhenAll(orderedPeerIds.Select(async peerId =>
            (peerId, delivered: await SendToPeerAsync(peerId, message))));

        var deliveredPeerIds = results
            .Where(result => result.delivered)
            .Select(result => result.peerId)
            .ToList();
        return new SendResult(deliveredPeerIds.Count, results.Length - deliveredPeerIds.Count, deliveredPeerIds);
    }

    public Task<bool> SendAcknowledgmentAsync(AckMessage acknowledgment, string recipientPeerId)
    {
        return SendToPeerAsync(recipientPeerId, acknowledgment);
    }

    private void StartTcpListener()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Any, PreferredTcpPort);
            _listener.Start();
        }
        catch (SocketException)
        {
            _listener = new TcpListener(IPAddress.Any, 0);
            _listener.Start();
        }

        ListenPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    private void StartDiscoveryClient()
    {
        _discoveryClient = new UdpClient
        {
            EnableBroadcast = true,
            MulticastLoopback = true
        };

        _discoveryClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _discoveryClient.ExclusiveAddressUse = false;
        _discoveryClient.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));

        foreach (var networkInterface in GetIPv4Interfaces())
        {
            try
            {
                var address = networkInterface.GetIPProperties().UnicastAddresses
                    .FirstOrDefault(candidate => candidate.Address.AddressFamily == AddressFamily.InterNetwork)?.Address;

                if (address is not null)
                {
                    _discoveryClient.JoinMulticastGroup(MulticastAddress, address);
                }
            }
            catch (SocketException)
            {
                // Multicast is best-effort; broadcast discovery remains available.
            }
        }
    }

    private async Task RunAsyncSafely(Func<Task> loop)
    {
        try
        {
            await loop();
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!_shutdown.IsCancellationRequested)
            {
                ReportDiagnostic($"Network loop ended unexpectedly: {ex.Message}");
            }
        }
    }

    private void ReportDiagnostic(string message)
    {
        Debug.WriteLine($"Magnet: {message}");
        RaiseEvent(Diagnostic, message);
    }

    private async Task DiscoveryReceiveLoopAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            var client = _discoveryClient ?? throw new InvalidOperationException("Discovery is not started.");
            var result = await client.ReceiveAsync().WaitAsync(_shutdown.Token);
            HandlePresenceAnnouncement(result);
        }
    }

    private async Task PresenceBroadcastLoopAsync()
    {
        using var timer = new PeriodicTimer(PresenceInterval);
        while (await timer.WaitForNextTickAsync(_shutdown.Token))
        {
            await SendPresenceOnceAsync();
        }
    }

    private async Task PeerMaintenanceLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(_shutdown.Token))
        {
            var now = DateTime.UtcNow;
            foreach (var pair in _peers)
            {
                var state = pair.Value;
                bool expired;
                lock (state.Sync)
                {
                    expired = now - state.LastSeenUtc > PeerTimeout;
                }

                if (expired && _peers.TryRemove(pair.Key, out _))
                {
                    RaiseEvent(PeerDeparted, pair.Key);
                    if (_connections.TryRemove(pair.Key, out var connection))
                    {
                        connection.Dispose();
                    }

                    continue;
                }

                if (ShouldInitiateConnection(pair.Key) && ShouldRetryConnection(state, now))
                {
                    _ = RunAsyncSafely(() => ConnectToPeerAsync(state));
                }
            }

            foreach (var pair in _connections)
            {
                if (!_peers.ContainsKey(pair.Key) &&
                    now - pair.Value.EstablishedUtc > UnknownConnectionGrace &&
                    _connections.TryRemove(pair.Key, out var unknownConnection))
                {
                    unknownConnection.Dispose();
                }
            }
        }
    }

    private async Task AcceptLoopAsync()
    {
        var listener = _listener ?? throw new InvalidOperationException("TCP listener is not started.");
        while (!_shutdown.IsCancellationRequested)
        {
            var tcpClient = await listener.AcceptTcpClientAsync(_shutdown.Token);
            var remoteAddress = (tcpClient.Client.RemoteEndPoint as IPEndPoint)?.Address;
            if (remoteAddress is null || !IsLocalLanAddress(remoteAddress) || !TryTrackHandshake(remoteAddress))
            {
                tcpClient.Dispose();
                continue;
            }

            try
            {
                await _handshakeSlots.WaitAsync(_shutdown.Token);
            }
            catch
            {
                UntrackHandshake(remoteAddress);
                tcpClient.Dispose();
                throw;
            }

            _ = RunAsyncSafely(async () =>
            {
                try
                {
                    await EstablishConnectionAsync(tcpClient, isOutgoing: false, expectedPeerId: null);
                }
                finally
                {
                    _handshakeSlots.Release();
                    UntrackHandshake(remoteAddress);
                }
            });
        }
    }

    private bool TryTrackHandshake(IPAddress address)
    {
        lock (_handshakeTrackingLock)
        {
            var count = _handshakesByAddress.GetValueOrDefault(address);
            if (count >= MaxHandshakesPerAddress)
            {
                return false;
            }

            _handshakesByAddress[address] = count + 1;
            return true;
        }
    }

    private void UntrackHandshake(IPAddress address)
    {
        lock (_handshakeTrackingLock)
        {
            var count = _handshakesByAddress.GetValueOrDefault(address);
            if (count <= 1)
            {
                _handshakesByAddress.Remove(address);
            }
            else
            {
                _handshakesByAddress[address] = count - 1;
            }
        }
    }

    private async Task ConnectToPeerAsync(PeerState state)
    {
        if (Interlocked.CompareExchange(ref state.Connecting, 1, 0) != 0)
        {
            return;
        }

        try
        {
            PeerInfo snapshot;
            IPEndPoint endpoint;
            lock (state.Sync)
            {
                snapshot = state.Info;
                endpoint = state.EndPoint;
                state.LastConnectAttemptUtc = DateTime.UtcNow;
            }

            if (_connections.ContainsKey(snapshot.PeerId))
            {
                return;
            }

            var tcpClient = new TcpClient();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                await tcpClient.ConnectAsync(endpoint.Address, snapshot.TcpPort, timeout.Token);
                await EstablishConnectionAsync(tcpClient, isOutgoing: true, expectedPeerId: snapshot.PeerId);
            }
            catch
            {
                tcpClient.Dispose();
                throw;
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ReportDiagnostic($"Peer connection attempt failed: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref state.Connecting, 0);
        }
    }

    private async Task EstablishConnectionAsync(TcpClient tcpClient, bool isOutgoing, string? expectedPeerId)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        SslStream? sslStream = null;
        try
        {
            sslStream = new SslStream(
                tcpClient.GetStream(),
                leaveInnerStreamOpen: false);

            if (isOutgoing)
            {
                await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = "magnet.peer",
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    RemoteCertificateValidationCallback = RequireCertificateForPostHandshakeValidation,
                    ClientCertificates = new X509CertificateCollection { _deviceIdentity.Certificate }
                }, timeout.Token);
            }
            else
            {
                await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _deviceIdentity.Certificate,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    RemoteCertificateValidationCallback = RequireCertificateForPostHandshakeValidation,
                    ClientCertificateRequired = true
                }, timeout.Token);
            }

            var hello = new HelloMessage
            {
                PeerId = PeerId,
                DisplayName = _displayName,
                DeviceName = _deviceIdentity.DeviceName,
                PeerIdSignature = _deviceIdentity.SignPeerId(PeerId)
            };

            await WriteFrameAsync(sslStream, JsonSerializer.SerializeToUtf8Bytes(hello, JsonOptions), timeout.Token);
            var remoteHelloBytes = await ReadFrameAsync(sslStream, timeout.Token);
            var remoteHello = JsonSerializer.Deserialize<HelloMessage>(remoteHelloBytes, JsonOptions);

            if (remoteHello is null ||
                string.IsNullOrWhiteSpace(remoteHello.PeerId) ||
                string.IsNullOrWhiteSpace(remoteHello.DisplayName) ||
                string.IsNullOrWhiteSpace(remoteHello.DeviceName) ||
                string.IsNullOrWhiteSpace(remoteHello.PeerIdSignature) ||
                remoteHello.DeviceName.Length > 128 ||
                remoteHello.PeerId == PeerId ||
                (expectedPeerId is not null && !string.Equals(remoteHello.PeerId, expectedPeerId, StringComparison.Ordinal)))
            {
                throw new InvalidDataException("Invalid Magnet peer handshake.");
            }

            if (sslStream.RemoteCertificate is not X509Certificate2 remoteCertificate)
            {
                throw new AuthenticationException("The Magnet peer did not provide a device certificate.");
            }

            if (!DeviceIdentity.VerifyPeerIdSignature(
                    remoteCertificate,
                    remoteHello.PeerId,
                    remoteHello.PeerIdSignature))
            {
                throw new AuthenticationException("The Magnet peer identity proof is invalid.");
            }

            var remoteDeviceFingerprint = DeviceIdentity.GetPublicKeyFingerprint(remoteCertificate);
            if (_peers.TryGetValue(remoteHello.PeerId, out var discoveredPeer))
            {
                string expectedDeviceFingerprint;
                lock (discoveredPeer.Sync)
                {
                    expectedDeviceFingerprint = discoveredPeer.Info.DeviceFingerprint;
                }

                if (!string.IsNullOrWhiteSpace(expectedDeviceFingerprint) &&
                    !string.Equals(expectedDeviceFingerprint, remoteDeviceFingerprint, StringComparison.OrdinalIgnoreCase))
                {
                    throw new AuthenticationException("The Magnet peer certificate does not match its discovery identity.");
                }
            }

            if (!_deviceTrustStore.TrustOrValidate(remoteHello.DeviceName, remoteDeviceFingerprint))
            {
                throw new AuthenticationException("The Magnet peer device certificate does not match its trusted identity.");
            }

            var connection = new PeerConnection(
                remoteHello.PeerId,
                remoteHello.DisplayName,
                remoteDeviceFingerprint,
                tcpClient,
                sslStream);
            if (!TryRegisterConnection(connection))
            {
                throw new InvalidDataException("A connection already exists for this Magnet peer.");
            }

            MarkPeerSeen(remoteHello.PeerId, remoteHello.DisplayName, null);
            _ = RunAsyncSafely(() => ReceiveMessagesLoopAsync(connection));
        }
        catch
        {
            sslStream?.Dispose();
            tcpClient.Dispose();
            throw;
        }
    }

    private static bool RequireCertificateForPostHandshakeValidation(
        object sender,
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors sslPolicyErrors)
    {
        return certificate is not null;
    }

    private bool TryRegisterConnection(PeerConnection connection)
    {
        lock (_connectionRegistrationLock)
        {
            if (_connections.Count >= MaxPeerConnections ||
                (connection.RemoteAddress is not null &&
                 _connections.Values.Count(existingConnection =>
                     existingConnection.IsConnected &&
                     Equals(existingConnection.RemoteAddress, connection.RemoteAddress)) >= MaxPeerConnectionsPerAddress))
            {
                return false;
            }

            if (_connections.TryGetValue(connection.PeerId, out var existing) && existing.IsConnected)
            {
                return false;
            }

            _connections[connection.PeerId] = connection;
            return true;
        }
    }

    private async Task ReceiveMessagesLoopAsync(PeerConnection connection)
    {
        try
        {
            while (!_shutdown.IsCancellationRequested && connection.IsConnected)
            {
                var payload = await ReadFrameAsync(connection.Stream, _shutdown.Token);
                if (!connection.TryConsumeFrameBudget(MaxFramesPerPeerPerSecond))
                {
                    ReportDiagnostic($"Peer {connection.PeerId} exceeded the frame rate limit.");
                    break;
                }

                HandleNetworkFrame(payload, connection);
            }
        }
        catch (EndOfStreamException)
        {
        }
        catch (IOException)
        {
        }
        finally
        {
            if (_connections.TryGetValue(connection.PeerId, out var current) && ReferenceEquals(current, connection))
            {
                _connections.TryRemove(connection.PeerId, out _);
            }

            connection.Dispose();
        }
    }

    private void HandleNetworkFrame(byte[] payload, PeerConnection connection)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (!document.RootElement.TryGetProperty("type", out var typeElement))
            {
                return;
            }

            switch (typeElement.GetString())
            {
                case "identity":
                    var identity = JsonSerializer.Deserialize<IdentityMessage>(payload, JsonOptions);
                    if (identity is not null &&
                        identity.PeerId == connection.PeerId &&
                        !string.IsNullOrWhiteSpace(identity.DisplayName))
                    {
                        connection.UpdateDisplayName(identity.DisplayName);
                        MarkPeerSeen(connection.PeerId, identity.DisplayName, null);
                    }
                    break;
                case "chat":
                    var chat = JsonSerializer.Deserialize<ChatMessage>(payload, JsonOptions);
                    if (chat is not null &&
                        chat.SenderId == connection.PeerId &&
                        (chat.RecipientId == "*" || chat.RecipientId == PeerId))
                    {
                        chat.SenderName = connection.DisplayName;
                        chat.SenderDeviceFingerprint = connection.DeviceFingerprint;
                        RaiseEvent(ChatReceived, chat);
                    }
                    break;
                case "ack":
                    var acknowledgment = JsonSerializer.Deserialize<AckMessage>(payload, JsonOptions);
                    if (acknowledgment is not null && acknowledgment.AcknowledgedById == connection.PeerId)
                    {
                        acknowledgment.AcknowledgedByName = connection.DisplayName;
                        RaiseEvent(AcknowledgmentReceived, acknowledgment);
                    }
                    break;
            }
        }
        catch (JsonException)
        {
        }
    }

    private async Task<bool> SendToPeerAsync<T>(string peerId, T message)
    {
        if (!_connections.TryGetValue(peerId, out var connection) || !connection.IsConnected)
        {
            return false;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            timeout.CancelAfter(SendTimeout);
            var payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
            await connection.SendAsync(payload, timeout.Token);
            return true;
        }
        catch
        {
            if (_connections.TryGetValue(peerId, out var current) &&
                ReferenceEquals(current, connection) &&
                _connections.TryRemove(peerId, out var failedConnection))
            {
                failedConnection.Dispose();
            }

            return false;
        }
    }

    private void HandlePresenceAnnouncement(UdpReceiveResult result)
    {
        if (!IsLocalLanAddress(result.RemoteEndPoint.Address))
        {
            return;
        }

        PresenceAnnouncement? announcement;
        try
        {
            announcement = JsonSerializer.Deserialize<PresenceAnnouncement>(result.Buffer, JsonOptions);
        }
        catch (JsonException)
        {
            return;
        }

        if (announcement is null ||
            announcement.Protocol != "Magnet/3" ||
            string.IsNullOrWhiteSpace(announcement.PeerId) ||
            string.IsNullOrWhiteSpace(announcement.DisplayName) ||
            string.IsNullOrWhiteSpace(announcement.DeviceFingerprint) ||
            announcement.DeviceFingerprint.Length != 64 ||
            announcement.PeerId == PeerId ||
            announcement.TcpPort <= 0 ||
            announcement.TcpPort > IPEndPoint.MaxPort)
        {
            return;
        }

        var endpoint = new IPEndPoint(result.RemoteEndPoint.Address, announcement.TcpPort);
        var info = new PeerInfo
        {
            PeerId = announcement.PeerId,
            DisplayName = announcement.DisplayName,
            DeviceFingerprint = announcement.DeviceFingerprint,
            TcpPort = announcement.TcpPort,
            EndPoint = endpoint,
            MriTechEnabled = announcement.MriTechEnabled
        };

        var isNew = false;
        var changed = false;
        PeerState state;
        lock (_peerAdmissionLock)
        {
            if (_peers.TryGetValue(announcement.PeerId, out var existingState))
            {
                state = existingState;
            }
            else
            {
                if (_peers.Count >= MaxDiscoveredPeers ||
                    _peers.Values.Count(IsPeerAtAddress) >= MaxDiscoveredPeersPerAddress)
                {
                    return;
                }

                state = new PeerState(info, endpoint);
                _peers[announcement.PeerId] = state;
                isNew = true;
            }
        }

        bool IsPeerAtAddress(PeerState peerState)
        {
            lock (peerState.Sync)
            {
                return Equals(peerState.EndPoint.Address, endpoint.Address);
            }
        }

        lock (state.Sync)
        {
            changed = !isNew &&
                      (!string.Equals(state.Info.DisplayName, info.DisplayName, StringComparison.Ordinal) ||
                       state.Info.TcpPort != info.TcpPort ||
                       !Equals(state.EndPoint.Address, endpoint.Address));
            state.Info = info;
            state.EndPoint = endpoint;
            state.LastSeenUtc = DateTime.UtcNow;
        }

        if (isNew)
        {
            RaiseEvent(PeerDiscovered, info);
        }
        else if (changed)
        {
            RaiseEvent(PeerChanged, info);
        }

        if (ShouldInitiateConnection(info.PeerId) && ShouldRetryConnection(state, DateTime.UtcNow))
        {
            _ = RunAsyncSafely(() => ConnectToPeerAsync(state));
        }
    }

    private void MarkPeerSeen(string peerId, string displayName, IPEndPoint? endpoint)
    {
        if (!_peers.TryGetValue(peerId, out var state))
        {
            return;
        }

        PeerInfo? changedPeer = null;
        lock (state.Sync)
        {
            state.LastSeenUtc = DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(displayName) && state.Info.DisplayName != displayName)
            {
                state.Info = new PeerInfo
                {
                    PeerId = state.Info.PeerId,
                    DisplayName = displayName,
                    DeviceFingerprint = state.Info.DeviceFingerprint,
                    TcpPort = state.Info.TcpPort,
                    EndPoint = state.Info.EndPoint,
                    MriTechEnabled = state.Info.MriTechEnabled
                };
                changedPeer = state.Info;
            }
        }

        if (changedPeer is not null)
        {
            RaiseEvent(PeerChanged, changedPeer);
        }
    }

    private bool ShouldInitiateConnection(string remotePeerId)
    {
        return string.CompareOrdinal(PeerId, remotePeerId) < 0;
    }

    private static bool ShouldRetryConnection(PeerState state, DateTime now)
    {
        lock (state.Sync)
        {
            return now - state.LastConnectAttemptUtc >= ConnectRetryInterval;
        }
    }

    private static PeerInfo? GetPeerSnapshot(PeerState state)
    {
        lock (state.Sync)
        {
            return state.Info;
        }
    }

    private async Task SendPresenceOnceAsync()
    {
        if (_discoveryClient is null || ListenPort <= 0)
        {
            return;
        }

        var announcement = new PresenceAnnouncement
        {
            PeerId = PeerId,
            DisplayName = _displayName,
            DeviceFingerprint = _deviceIdentity.PublicKeyFingerprint,
            TcpPort = ListenPort,
            MriTechEnabled = _mriTechEnabled,
            TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        var payload = JsonSerializer.SerializeToUtf8Bytes(announcement, JsonOptions);
        foreach (var endpoint in GetDiscoveryEndpoints())
        {
            try
            {
                await _discoveryClient.SendAsync(payload, payload.Length, endpoint);
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException) when (_shutdown.IsCancellationRequested)
            {
            }
        }
    }

    private static List<IPEndPoint> GetDiscoveryEndpoints()
    {
        var endpoints = new List<IPEndPoint>
        {
            new(IPAddress.Broadcast, DiscoveryPort),
            new(MulticastAddress, DiscoveryPort)
        };

        var seen = new HashSet<string>(endpoints.Select(endpoint => endpoint.Address.ToString()));
        foreach (var networkInterface in GetIPv4Interfaces())
        {
            foreach (var unicast in networkInterface.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is null)
                {
                    continue;
                }

                var broadcast = GetBroadcastAddress(unicast.Address, unicast.IPv4Mask);
                if (broadcast is not null && seen.Add(broadcast.ToString()))
                {
                    endpoints.Add(new IPEndPoint(broadcast, DiscoveryPort));
                }
            }
        }

        return endpoints;
    }

    private bool IsLocalLanAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var candidateBytes = address.GetAddressBytes();
        foreach (var network in GetCurrentLocalNetworks())
        {
            if (candidateBytes.Length != network.Address.Length || candidateBytes.Length != network.Mask.Length)
            {
                continue;
            }

            var matches = true;
            for (var index = 0; index < candidateBytes.Length; index++)
            {
                if ((candidateBytes[index] & network.Mask[index]) != (network.Address[index] & network.Mask[index]))
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                return true;
            }
        }

        return false;
    }

    private List<(byte[] Address, byte[] Mask)> GetCurrentLocalNetworks()
    {
        lock (_localNetworksLock)
        {
            if (DateTime.UtcNow - _localNetworksRefreshedUtc >= LocalNetworkRefreshInterval)
            {
                _localNetworks = GetLocalIPv4Networks();
                _localNetworksRefreshedUtc = DateTime.UtcNow;
            }

            return _localNetworks;
        }
    }

    private static List<(byte[] Address, byte[] Mask)> GetLocalIPv4Networks()
    {
        var networks = new List<(byte[] Address, byte[] Mask)>();
        foreach (var networkInterface in GetIPv4Interfaces())
        {
            foreach (var unicast in networkInterface.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork && unicast.IPv4Mask is not null)
                {
                    networks.Add((unicast.Address.GetAddressBytes(), unicast.IPv4Mask.GetAddressBytes()));
                }
            }
        }

        return networks;
    }

    private static IEnumerable<NetworkInterface> GetIPv4Interfaces()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(networkInterface => networkInterface.OperationalStatus == OperationalStatus.Up &&
                                       networkInterface.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                       networkInterface.Supports(NetworkInterfaceComponent.IPv4));
    }

    private static IPAddress? GetBroadcastAddress(IPAddress address, IPAddress mask)
    {
        var addressBytes = address.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();
        if (addressBytes.Length != 4 || maskBytes.Length != 4)
        {
            return null;
        }

        var broadcastBytes = new byte[4];
        for (var index = 0; index < 4; index++)
        {
            broadcastBytes[index] = (byte)((addressBytes[index] & maskBytes[index]) | ~maskBytes[index]);
        }

        return new IPAddress(broadcastBytes);
    }

    private static async Task WriteFrameAsync(Stream stream, byte[] payload, CancellationToken cancellationToken)
    {
        if (payload.Length > 256 * 1024)
        {
            throw new InvalidOperationException("Message exceeds the maximum frame size.");
        }

        var length = IPAddress.HostToNetworkOrder(payload.Length);
        var lengthBytes = BitConverter.GetBytes(length);
        await stream.WriteAsync(lengthBytes, cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var lengthBytes = await ReadExactlyAsync(stream, 4, cancellationToken);
        var length = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(lengthBytes));
        if (length <= 0 || length > 256 * 1024)
        {
            throw new InvalidDataException("Invalid Magnet frame length.");
        }

        return await ReadExactlyAsync(stream, length, cancellationToken);
    }

    private static async Task<byte[]> ReadExactlyAsync(Stream stream, int length, CancellationToken cancellationToken)
    {
        var buffer = new byte[length];
        var offset = 0;
        while (offset < length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, length - offset), cancellationToken);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            offset += read;
        }

        return buffer;
    }

    private void RaiseEvent<T>(EventHandler<T>? handler, T args)
    {
        if (handler is null)
        {
            return;
        }

        if (_uiContext is null)
        {
            handler(this, args);
            return;
        }

        _uiContext.Post(_ => handler(this, args), null);
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        _discoveryClient?.Dispose();
        _listener?.Stop();

        foreach (var connection in _connections.Values)
        {
            connection.Dispose();
        }

        _connections.Clear();
        _deviceIdentity.Dispose();
        _shutdown.Dispose();
    }

    private sealed class PeerState
    {
        public PeerState(PeerInfo info, IPEndPoint endPoint)
        {
            Info = info;
            EndPoint = endPoint;
            LastSeenUtc = DateTime.UtcNow;
        }

        public object Sync { get; } = new();
        public PeerInfo Info { get; set; }
        public IPEndPoint EndPoint { get; set; }
        public DateTime LastSeenUtc { get; set; }
        public DateTime LastConnectAttemptUtc { get; set; } = DateTime.MinValue;
        public int Connecting;
    }

    private sealed class PeerConnection : IDisposable
    {
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly object _rateLimitSync = new();
        private DateTime _rateWindowStartedUtc = DateTime.UtcNow;
        private int _rateWindowFrames;
        private bool _disposed;

        public PeerConnection(
            string peerId,
            string displayName,
            string deviceFingerprint,
            TcpClient client,
            SslStream stream)
        {
            PeerId = peerId;
            DisplayName = displayName;
            DeviceFingerprint = deviceFingerprint;
            Client = client;
            Stream = stream;
            RemoteAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
        }

        public string PeerId { get; }
        public string DisplayName { get; private set; }
        public string DeviceFingerprint { get; }
        public TcpClient Client { get; }
        public SslStream Stream { get; }
        public IPAddress? RemoteAddress { get; }
        public DateTime EstablishedUtc { get; } = DateTime.UtcNow;
        public bool IsConnected => !_disposed && Client.Connected;

        public bool TryConsumeFrameBudget(int maxFramesPerSecond)
        {
            lock (_rateLimitSync)
            {
                var now = DateTime.UtcNow;
                if (now - _rateWindowStartedUtc >= TimeSpan.FromSeconds(1))
                {
                    _rateWindowStartedUtc = now;
                    _rateWindowFrames = 0;
                }

                if (_rateWindowFrames >= maxFramesPerSecond)
                {
                    return false;
                }

                _rateWindowFrames++;
                return true;
            }
        }

        public void UpdateDisplayName(string displayName)
        {
            DisplayName = displayName;
        }

        public async Task SendAsync(byte[] payload, CancellationToken cancellationToken)
        {
            await _writeLock.WaitAsync(cancellationToken);
            try
            {
                await WriteFrameAsync(Stream, payload, cancellationToken);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try { Stream.Dispose(); } catch { }
            try { Client.Dispose(); } catch { }
            _writeLock.Dispose();
        }
    }
}

public readonly record struct SendResult(int Sent, int Failed, IReadOnlyList<string> DeliveredPeerIds);
