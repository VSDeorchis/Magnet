using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using Magnet;
using Magnet.Models;
using Magnet.Services;

using var alice = new NetworkService(
    null,
    "Alice MRI",
    mriTechEnabled: true,
    DeviceIdentity.CreateEphemeralForTests("AliceTestDevice"),
    DeviceTrustStore.CreateEphemeralForTests());
using var bob = new NetworkService(
    null,
    "Bob Front Desk",
    mriTechEnabled: false,
    DeviceIdentity.CreateEphemeralForTests("BobTestDevice"),
    DeviceTrustStore.CreateEphemeralForTests());

var aliceSawBob = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var bobSawAlice = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var bobReceivedChat = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
var aliceReceivedChat = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
var aliceReceivedAck = new TaskCompletionSource<AckMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

alice.PeerDiscovered += (_, peer) =>
{
    if (peer.PeerId == bob.PeerId)
    {
        aliceSawBob.TrySetResult();
    }
};

bob.PeerDiscovered += (_, peer) =>
{
    if (peer.PeerId == alice.PeerId)
    {
        bobSawAlice.TrySetResult();
    }
};

bob.ChatReceived += (_, message) =>
{
    if (message.SenderId == alice.PeerId)
    {
        bobReceivedChat.TrySetResult(message);
    }
};

alice.ChatReceived += (_, message) => aliceReceivedChat.TrySetResult(message);

alice.AcknowledgmentReceived += (_, acknowledgment) =>
{
    if (acknowledgment.AcknowledgedById == bob.PeerId)
    {
        aliceReceivedAck.TrySetResult(acknowledgment);
    }
};

alice.Diagnostic += (_, message) => Console.Error.WriteLine($"alice: {message}");
bob.Diagnostic += (_, message) => Console.Error.WriteLine($"bob: {message}");

try
{
    await alice.StartAsync();
    await bob.StartAsync();

    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    await Task.WhenAll(aliceSawBob.Task, bobSawAlice.Task).WaitAsync(timeout.Token);
    Console.WriteLine("PASS: peers discovered each other");

    var chat = new ChatMessage
    {
        SenderId = alice.PeerId,
        SenderName = "Alice MRI",
        RecipientId = bob.PeerId,
        Body = "Ready for next patient",
        Kind = "ready",
        RequiresAcknowledgment = true,
        SentAt = DateTimeOffset.Now
    };

    SendResult sendResult = default;
    while (!timeout.IsCancellationRequested)
    {
        sendResult = await alice.SendChatAsync(chat, [bob.PeerId]);
        if (sendResult.Sent == 1)
        {
            break;
        }

        await Task.Delay(500, timeout.Token);
    }

    if (sendResult.Sent != 1)
    {
        throw new InvalidOperationException("Alice could not send the encrypted chat frame to Bob.");
    }

    var received = await bobReceivedChat.Task.WaitAsync(timeout.Token);
    if (received.Body != chat.Body || received.Id != chat.Id || !received.RequiresAcknowledgment)
    {
        throw new InvalidOperationException("Bob received a corrupted or incorrect message.");
    }

    Console.WriteLine("PASS: encrypted direct chat frame delivered");

    var acknowledgment = new AckMessage
    {
        MessageId = received.Id,
        AcknowledgedById = bob.PeerId,
        AcknowledgedByName = "Bob Front Desk",
        AcknowledgedAt = DateTimeOffset.Now
    };

    if (!await bob.SendAcknowledgmentAsync(acknowledgment, alice.PeerId))
    {
        throw new InvalidOperationException("Bob could not send the acknowledgment to Alice.");
    }

    var receivedAck = await aliceReceivedAck.Task.WaitAsync(timeout.Token);
    if (receivedAck.MessageId != chat.Id)
    {
        throw new InvalidOperationException("Alice received an acknowledgment for the wrong message.");
    }

    Console.WriteLine("PASS: acknowledgment delivered");

    bobReceivedChat = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    var etaChat = new ChatMessage
    {
        SenderId = alice.PeerId,
        SenderName = "Alice MRI",
        RecipientId = bob.PeerId,
        Body = "Scan is estimated to complete in 12 minutes.",
        Kind = "scanEta",
        EtaMinutes = 12,
        SentAt = DateTimeOffset.Now
    };

    var etaSendResult = await alice.SendChatAsync(etaChat, [bob.PeerId]);
    var receivedEta = await bobReceivedChat.Task.WaitAsync(timeout.Token);
    if (etaSendResult.Sent != 1 ||
        receivedEta.Kind != "scanEta" ||
        receivedEta.EtaMinutes != 12 ||
        receivedEta.Body != etaChat.Body ||
        !string.Equals(receivedEta.SenderDeviceFingerprint, alice.DeviceFingerprint, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Bob did not receive intact scan ETA metadata.");
    }

    Console.WriteLine("PASS: scan ETA metadata delivered");

    var countdownWindowStart = DateTimeOffset.Now.AddMinutes(2);
    var countdownModel = ScanEtaStatusModel.FromNetwork(
        new ChatMessage
        {
            SenderId = alice.PeerId,
            SenderName = "Alice MRI",
            RecipientId = bob.PeerId,
            Body = "Countdown origin probe",
            Kind = "scanEta",
            EtaMinutes = 2,
            SentAt = DateTimeOffset.MaxValue
        },
        isMine: false);
    var countdownWindowEnd = DateTimeOffset.Now.AddMinutes(2);
    if (countdownModel is null ||
        countdownModel.EndsAt < countdownWindowStart.AddSeconds(-1) ||
        countdownModel.EndsAt > countdownWindowEnd.AddSeconds(1))
    {
        throw new InvalidOperationException("Scan ETA countdowns do not use recipient-local time safely.");
    }

    Console.WriteLine("PASS: scan ETA countdowns use recipient-local time safely");

    var ordinaryMessageWithEtaMetadata = ScanEtaStatusModel.FromNetwork(
        new ChatMessage
        {
            SenderId = alice.PeerId,
            SenderName = "Alice MRI",
            RecipientId = bob.PeerId,
            Body = "Ordinary chat carrying unexpected ETA metadata",
            Kind = "normal",
            EtaMinutes = 2,
            SentAt = DateTimeOffset.Now
        },
        isMine: false);
    if (ordinaryMessageWithEtaMetadata is not null)
    {
        throw new InvalidOperationException("Ordinary chat metadata must not create scan countdowns.");
    }

    Console.WriteLine("PASS: ordinary chat cannot create scan countdowns");

    var forgedChat = new ChatMessage
    {
        SenderId = "mallory-forged-id",
        SenderName = "Mallory",
        RecipientId = alice.PeerId,
        Body = "Forged message",
        SentAt = DateTimeOffset.Now
    };

    var forgedSendResult = await bob.SendChatAsync(forgedChat, [alice.PeerId]);
    if (forgedSendResult.Sent != 1)
    {
        throw new InvalidOperationException("The forged-frame probe could not be sent.");
    }

    try
    {
        await aliceReceivedChat.Task.WaitAsync(TimeSpan.FromSeconds(2));
        throw new InvalidOperationException("Alice accepted a chat whose sender did not match the connection peer.");
    }
    catch (TimeoutException)
    {
        Console.WriteLine("PASS: forged sender identity rejected");
    }

    var spoofedNameChat = new ChatMessage
    {
        SenderId = bob.PeerId,
        SenderName = "Alice MRI",
        RecipientId = alice.PeerId,
        Body = "Name spoofing probe",
        SentAt = DateTimeOffset.Now
    };

    var spoofedNameSendResult = await bob.SendChatAsync(spoofedNameChat, [alice.PeerId]);
    if (spoofedNameSendResult.Sent != 1)
    {
        throw new InvalidOperationException("The display-name probe could not be sent.");
    }

    var normalizedNameChat = await aliceReceivedChat.Task.WaitAsync(timeout.Token);
    if (normalizedNameChat.SenderName != "Bob Front Desk")
    {
        throw new InvalidOperationException("Alice accepted a spoofed chat display name.");
    }

    aliceReceivedAck = new TaskCompletionSource<AckMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    var spoofedNameAcknowledgment = new AckMessage
    {
        MessageId = chat.Id,
        AcknowledgedById = bob.PeerId,
        AcknowledgedByName = "Alice MRI",
        AcknowledgedAt = DateTimeOffset.Now
    };

    if (!await bob.SendAcknowledgmentAsync(spoofedNameAcknowledgment, alice.PeerId))
    {
        throw new InvalidOperationException("The acknowledgment display-name probe could not be sent.");
    }

    var normalizedNameAcknowledgment = await aliceReceivedAck.Task.WaitAsync(timeout.Token);
    if (normalizedNameAcknowledgment.AcknowledgedByName != "Bob Front Desk")
    {
        throw new InvalidOperationException("Alice accepted a spoofed acknowledgment display name.");
    }

    Console.WriteLine("PASS: authenticated peer display names are enforced");

    aliceReceivedChat = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    var aliceSawBobRename = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    alice.PeerChanged += (_, peer) =>
    {
        if (peer.PeerId == bob.PeerId)
        {
            aliceSawBobRename.TrySetResult(peer.DisplayName);
        }
    };
    await bob.UpdateIdentityAsync("Bob Updated", mriTechEnabled: false);
    if (await aliceSawBobRename.Task.WaitAsync(timeout.Token) != "Bob Updated")
    {
        throw new InvalidOperationException("Alice's roster was not notified of Bob's updated display name.");
    }
    var renamedPeerChat = new ChatMessage
    {
        SenderId = bob.PeerId,
        SenderName = "Bob Front Desk",
        RecipientId = alice.PeerId,
        Body = "Renamed peer probe",
        SentAt = DateTimeOffset.Now
    };

    var renamedPeerSendResult = await bob.SendChatAsync(renamedPeerChat, [alice.PeerId]);
    if (renamedPeerSendResult.Sent != 1)
    {
        throw new InvalidOperationException("The renamed-peer probe could not be sent.");
    }

    var receivedRenamedPeerChat = await aliceReceivedChat.Task.WaitAsync(timeout.Token);
    if (receivedRenamedPeerChat.SenderName != "Bob Updated")
    {
        throw new InvalidOperationException("Alice did not receive Bob's updated authenticated display name.");
    }

    Console.WriteLine("PASS: display-name updates propagate on authenticated connections");

    using var originalIdentity = DeviceIdentity.CreateEphemeralForTests("SharedTestDevice");
    using var replacementIdentity = DeviceIdentity.CreateEphemeralForTests("SharedTestDevice");
    using var otherIdentity = DeviceIdentity.CreateEphemeralForTests("OtherTestDevice");
    var trustStore = DeviceTrustStore.CreateEphemeralForTests();
    if (!trustStore.TrustOrValidate("SharedTestDevice", originalIdentity.PublicKeyFingerprint) ||
        !trustStore.TrustOrValidate("SharedTestDevice", originalIdentity.PublicKeyFingerprint) ||
        trustStore.TrustOrValidate("SharedTestDevice", replacementIdentity.PublicKeyFingerprint) ||
        !trustStore.TrustOrValidate("OtherTestDevice", originalIdentity.PublicKeyFingerprint) ||
        trustStore.TrustOrValidate("SharedTestDevice", replacementIdentity.PublicKeyFingerprint) ||
        trustStore.TrustOrValidate("OtherTestDevice", otherIdentity.PublicKeyFingerprint))
    {
        throw new InvalidOperationException("Device trust-on-first-use validation behaved incorrectly.");
    }

    Console.WriteLine("PASS: device trust pins keys across device renames");

    using var concurrentIdentityA = DeviceIdentity.CreateEphemeralForTests("ConcurrentTestDeviceA");
    using var concurrentIdentityB = DeviceIdentity.CreateEphemeralForTests("ConcurrentTestDeviceB");
    var concurrentTrustPath = Path.Combine(
        Path.GetTempPath(),
        $"magnet-trust-test-{Guid.NewGuid():N}.json");
    try
    {
        var firstStore = DeviceTrustStore.CreatePersistentForTests(concurrentTrustPath);
        var secondStore = DeviceTrustStore.CreatePersistentForTests(concurrentTrustPath);
        var firstTask = Task.Run(() => firstStore.TrustOrValidate(
            "ConcurrentTestDeviceA",
            concurrentIdentityA.PublicKeyFingerprint));
        var secondTask = Task.Run(() => secondStore.TrustOrValidate(
            "ConcurrentTestDeviceB",
            concurrentIdentityB.PublicKeyFingerprint));
        var results = await Task.WhenAll(firstTask, secondTask);

        if (!results[0] ||
            !results[1] ||
            !firstStore.TrustOrValidate("ConcurrentTestDeviceA", concurrentIdentityA.PublicKeyFingerprint) ||
            !firstStore.TrustOrValidate("ConcurrentTestDeviceB", concurrentIdentityB.PublicKeyFingerprint) ||
            !secondStore.TrustOrValidate("ConcurrentTestDeviceA", concurrentIdentityA.PublicKeyFingerprint) ||
            !secondStore.TrustOrValidate("ConcurrentTestDeviceB", concurrentIdentityB.PublicKeyFingerprint))
        {
            throw new InvalidOperationException("Concurrent trust stores did not preserve both device pins.");
        }

        Console.WriteLine("PASS: concurrent trust stores merge device pins");
    }
    finally
    {
        foreach (var path in new[] { concurrentTrustPath, concurrentTrustPath + ".lock" })
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Best-effort test file cleanup.
            }
        }
    }

    var persistentKeyName = $"MagnetPersistTest-{Guid.NewGuid():N}";
    try
    {
        string firstFingerprint;
        using (var firstIdentity = DeviceIdentity.LoadOrCreatePersistent(persistentKeyName))
        {
            firstFingerprint = firstIdentity.PublicKeyFingerprint;
        }

        string reloadedFingerprint;
        using (var reloadedIdentity = DeviceIdentity.LoadOrCreatePersistent(persistentKeyName))
        {
            reloadedFingerprint = reloadedIdentity.PublicKeyFingerprint;
        }

        if (firstFingerprint != reloadedFingerprint)
        {
            throw new InvalidOperationException("Reloading a persistent device identity changed its public key.");
        }

        Console.WriteLine("PASS: persistent device identity survives restart");
    }
    finally
    {
        try
        {
            if (CngKey.Exists(persistentKeyName))
            {
                using var testKey = CngKey.Open(persistentKeyName);
                testKey.Delete();
            }
        }
        catch
        {
            // Best-effort test key cleanup.
        }
    }

    using var signingIdentity = DeviceIdentity.CreateEphemeralForTests("SigningTestDevice");
    using var wrongIdentity = DeviceIdentity.CreateEphemeralForTests("WrongSigningTestDevice");
    var peerProof = signingIdentity.SignPeerId("test-peer");
    if (!DeviceIdentity.VerifyPeerIdSignature(signingIdentity.Certificate, "test-peer", peerProof) ||
        DeviceIdentity.VerifyPeerIdSignature(signingIdentity.Certificate, "other-peer", peerProof) ||
        DeviceIdentity.VerifyPeerIdSignature(wrongIdentity.Certificate, "test-peer", peerProof))
    {
        throw new InvalidOperationException("Device peer identity proof validation behaved incorrectly.");
    }

    Console.WriteLine("PASS: device peer identity proofs verify correctly");

    using var viewModelNetwork = new NetworkService(
        null,
        "ViewModel Test",
        mriTechEnabled: true,
        DeviceIdentity.CreateEphemeralForTests("ViewModelTestDevice"),
        DeviceTrustStore.CreateEphemeralForTests());
    var viewModel = new MainViewModel(viewModelNetwork, new UserPreferences());
    ChatMessage CreateEta(string recipientId, string recipientDeviceFingerprint = "", string senderDeviceFingerprint = "")
    {
        return new ChatMessage
        {
            SenderId = "sender-one",
            SenderName = "Alice MRI",
            SenderDeviceFingerprint = senderDeviceFingerprint,
            RecipientId = recipientId,
            RecipientDeviceFingerprint = recipientDeviceFingerprint,
            Body = "Scan ETA",
            Kind = "scanEta",
            EtaMinutes = 5,
            SentAt = DateTimeOffset.Now
        };
    }

    ChatMessage CreateInboundEta(string senderId, string senderDeviceFingerprint = "")
    {
        return new ChatMessage
        {
            SenderId = senderId,
            SenderName = "Other MRI Tech",
            SenderDeviceFingerprint = senderDeviceFingerprint,
            RecipientId = "*",
            Body = "Other scan ETA",
            Kind = "scanEta",
            EtaMinutes = 5,
            SentAt = DateTimeOffset.Now
        };
    }

    var firstEta = CreateEta("*");
    var secondEta = CreateEta("*");
    if (!viewModel.AddOrUpdateScanEta(firstEta, isMine: true) ||
        !viewModel.AddOrUpdateScanEta(secondEta, isMine: true) ||
        viewModel.ScanStatuses.Count != 1 ||
        viewModel.ScanStatuses[0].Id != secondEta.Id ||
        viewModel.ScanStatuses[0].CountdownText == "" ||
        !viewModel.HasScanStatuses ||
        viewModel.Messages.Count != 0)
    {
        throw new InvalidOperationException("Scan ETA countdown cards did not replace prior entries by sender.");
    }

    var directRevision = CreateEta("peer-a");
    viewModel.AddOrUpdateScanEta(directRevision, isMine: true);
    if (viewModel.ScanStatuses.Count != 1 ||
        viewModel.ScanStatuses[0].Id != directRevision.Id ||
        viewModel.Messages.Count != 0)
    {
        throw new InvalidOperationException("A direct ETA revision did not replace the sender machine's active card.");
    }

    var otherTechFirstEta = CreateInboundEta("other-tech", "stable-device-b");
    var otherTechSecondEta = CreateInboundEta("other-tech", "stable-device-b");
    viewModel.AddOrUpdateScanEta(otherTechFirstEta, isMine: false);
    viewModel.AddOrUpdateScanEta(otherTechSecondEta, isMine: false);
    var otherTechStatus = viewModel.ScanStatuses.FirstOrDefault(status =>
        status.SenderDeviceFingerprint == "stable-device-b");
    if (viewModel.ScanStatuses.Count != 2 ||
        otherTechStatus?.Id != otherTechSecondEta.Id)
    {
        throw new InvalidOperationException("A second MRI scanner did not keep an independent countdown card.");
    }

    var beforeRestartEta = CreateInboundEta("tech-before-restart", "stable-device-a");
    var afterRestartEta = CreateInboundEta("tech-after-restart", "stable-device-a");
    viewModel.AddOrUpdateScanEta(beforeRestartEta, isMine: false);
    viewModel.AddOrUpdateScanEta(afterRestartEta, isMine: false);
    var restartedDeviceStatus = viewModel.ScanStatuses.FirstOrDefault(status =>
        status.SenderDeviceFingerprint == "stable-device-a");
    if (viewModel.ScanStatuses.Count != 3 ||
        restartedDeviceStatus?.Id != afterRestartEta.Id)
    {
        throw new InvalidOperationException("A revised ETA did not follow the sender device across restart.");
    }

    viewModel.AddMessage(ChatMessageModel.System("divider probe"));
    if (viewModel.Messages.Count != 2 ||
        viewModel.Messages[0] is not DateDividerModel { Date: var dividerDate } ||
        dividerDate != DateTime.Today)
    {
        throw new InvalidOperationException("Date dividers behaved incorrectly.");
    }

    Console.WriteLine("PASS: date dividers and scan ETA countdown cards work correctly");

    const string colorIdentity = "stable-device-b";
    var lightUserColor = UserColorService.ColorFor(colorIdentity, useDarkTheme: false);
    var repeatedLightUserColor = UserColorService.ColorFor(colorIdentity, useDarkTheme: false);
    var darkUserColor = UserColorService.ColorFor(colorIdentity, useDarkTheme: true);
    var coloredChat = ChatMessageModel.FromNetwork(otherTechFirstEta, isMine: false);
    var coloredRosterItem = new RosterItem("Other MRI Tech")
    {
        PeerId = "other-tech",
        DeviceFingerprint = colorIdentity
    };
    var lightBubbleColor = UserColorService.BubbleColorFor(colorIdentity, useDarkTheme: false);
    var repeatedLightBubbleColor = UserColorService.BubbleColorFor(colorIdentity, useDarkTheme: false);
    var darkBubbleColor = UserColorService.BubbleColorFor(colorIdentity, useDarkTheme: true);
    var chatBrush = coloredChat.SenderColorBrush as SolidColorBrush;
    var bubbleBrush = coloredChat.SenderBubbleBrush as SolidColorBrush;
    var bubbleBorderBrush = coloredChat.SenderBubbleBorderBrush as SolidColorBrush;
    var rosterBrush = coloredRosterItem.UserColorBrush as SolidColorBrush;
    var scanBrush = otherTechStatus?.SenderColorBrush as SolidColorBrush;
    if (!lightUserColor.Equals(repeatedLightUserColor) ||
        lightUserColor.Equals(darkUserColor) ||
        !lightBubbleColor.Equals(repeatedLightBubbleColor) ||
        lightBubbleColor.Equals(darkBubbleColor) ||
        chatBrush is null ||
        bubbleBrush is null ||
        bubbleBorderBrush is null ||
        bubbleBrush.Color.Equals(chatBrush.Color) ||
        rosterBrush is null ||
        scanBrush is null ||
        !chatBrush.Color.Equals(rosterBrush.Color) ||
        !chatBrush.Color.Equals(scanBrush.Color))
    {
        throw new InvalidOperationException("Stable per-user colors behaved incorrectly.");
    }

    var startupPreferences = new UserPreferences { StartWithWindows = true };
    var startupCommand = StartupLaunchService.BuildRunCommand(@"C:\Office Tools\Magnet\Magnet.exe");
    if (!startupPreferences.Copy().StartWithWindows ||
        startupCommand != "\"C:\\Office Tools\\Magnet\\Magnet.exe\"")
    {
        throw new InvalidOperationException("Windows startup preference state behaved incorrectly.");
    }

    Console.WriteLine("PASS: stable user colors and startup preference state work correctly");

    var expiredStatus = new ScanEtaStatusModel
    {
        Id = "expired-eta",
        SenderId = "expired-sender",
        SenderName = "Expired MRI",
        RecipientId = "*",
        SentAt = DateTimeOffset.Now.AddMinutes(-6),
        EndsAt = DateTimeOffset.Now.AddSeconds(-1)
    };
    viewModel.ScanStatuses.Add(expiredStatus);
    viewModel.RefreshScanStatuses();
    if (viewModel.ScanStatuses.Any(status => status.Id == expiredStatus.Id))
    {
        throw new InvalidOperationException("An expired scan ETA countdown card did not disappear.");
    }

    Console.WriteLine("PASS: scan ETA countdown cards disappear at zero");

    using var failedEtaNetwork = new NetworkService(
        null,
        "Failed ETA Test",
        mriTechEnabled: true,
        DeviceIdentity.CreateEphemeralForTests("FailedEtaTestDevice"),
        DeviceTrustStore.CreateEphemeralForTests());
    var failedEtaViewModel = new MainViewModel(failedEtaNetwork, new UserPreferences());
    var deliveredExistingEta = CreateEta("*", senderDeviceFingerprint: failedEtaNetwork.DeviceFingerprint);
    failedEtaViewModel.AddOrUpdateScanEta(deliveredExistingEta, isMine: true);
    await failedEtaViewModel.SendScanEtaAsync(5);
    var failureNotice = failedEtaViewModel.Messages.OfType<ChatMessageModel>().LastOrDefault();
    if (failedEtaViewModel.ScanStatuses.Count != 1 ||
        failedEtaViewModel.ScanStatuses[0].Id != deliveredExistingEta.Id ||
        failureNotice?.Body != "Scan ETA not sent — no other users detected online")
    {
        throw new InvalidOperationException("An undelivered ETA must not replace the active countdown card.");
    }

    Console.WriteLine("PASS: undelivered scan ETAs do not replace active countdown cards");

    using var retentionNetwork = new NetworkService(
        null,
        "Retention Test",
        mriTechEnabled: false,
        DeviceIdentity.CreateEphemeralForTests("RetentionTestDevice"),
        DeviceTrustStore.CreateEphemeralForTests());
    var retentionViewModel = new MainViewModel(retentionNetwork, new UserPreferences());
    var yesterday = DateTime.Today.AddDays(-1);
    retentionViewModel.Messages.Add(new DateDividerModel(yesterday));
    retentionViewModel.Messages.Add(ChatMessageModel.System("evicted old-day message"));
    for (var index = 0; index < 301; index++)
    {
        retentionViewModel.AddMessage(ChatMessageModel.System($"retention probe {index}"));
    }

    if (retentionViewModel.Messages.OfType<ChatMessageModel>().Count() != 300 ||
        retentionViewModel.Messages.OfType<DateDividerModel>().Any(divider => divider.Date == yesterday) ||
        !retentionViewModel.Messages.OfType<DateDividerModel>().Any(divider => divider.Date == DateTime.Today))
    {
        throw new InvalidOperationException("Message retention left an empty date divider or incorrect chat count.");
    }

    Console.WriteLine("PASS: message retention removes empty date dividers");

    if (!UpdateService.TryParseReleaseVersion("v0.2.0", out var parsedReleaseVersion) ||
        parsedReleaseVersion.CompareTo(new Version(0, 1, 0, 0)) <= 0 ||
        UpdateService.TryParseReleaseVersion("v0.3.0-beta", out _) ||
        !UpdateService.TryParseReleaseVersion("0.2.1", out _))
    {
        throw new InvalidOperationException("Release version parsing behaved incorrectly.");
    }

    Console.WriteLine("PASS: release update versions parse correctly");

    var updateTestRoot = Path.Combine(Path.GetTempPath(), $"magnet-update-test-{Guid.NewGuid():N}");
    try
    {
        var updateBytes = Encoding.UTF8.GetBytes("test magnet update payload");
        var updateHash = Convert.ToHexString(SHA256.HashData(updateBytes));
        var updateStatePath = Path.Combine(updateTestRoot, "update-state.json");
        var updateDirectory = Path.Combine(updateTestRoot, "updates");
        Directory.CreateDirectory(updateDirectory);
        var supersededUpdatePath = Path.Combine(updateDirectory, "Magnet-9.9.8.exe");
        File.WriteAllBytes(supersededUpdatePath, Encoding.UTF8.GetBytes("superseded update payload"));
        File.WriteAllText(updateStatePath, JsonSerializer.Serialize(new
        {
            StagedVersion = "9.9.8",
            StagedExecutablePath = supersededUpdatePath
        }));
        using var updateHandler = new FakeUpdateReleaseHandler(updateBytes, updateHash);
        using var updateService = new UpdateService(
            new Version(0, 1, 0),
            updateStatePath,
            updateDirectory,
            updateHandler);
        UpdateReadyEventArgs? readyEvent = null;
        updateService.UpdateReady += (_, args) => readyEvent = args;

        var initialUpdateResult = await updateService.CheckForUpdatesAsync();
        var stagedFiles = Directory.Exists(Path.Combine(updateTestRoot, "updates"))
            ? Directory.GetFiles(Path.Combine(updateTestRoot, "updates"), "Magnet-9.9.9.exe")
            : [];
        if (initialUpdateResult.Status != UpdateCheckStatus.UpdateStaged ||
            initialUpdateResult.Version != "9.9.9" ||
            readyEvent?.Version != "9.9.9" ||
            stagedFiles.Length != 1 ||
            File.Exists(supersededUpdatePath) ||
            !File.ReadAllBytes(stagedFiles[0]).SequenceEqual(updateBytes) ||
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(stagedFiles[0]))) != updateHash)
        {
            throw new InvalidOperationException("The verified update was not staged correctly.");
        }

        Console.WriteLine("PASS: update release downloads verify and stage correctly");

        var skippedUpdateResult = await updateService.CheckForUpdatesAsync();
        var forcedUpdateResult = await updateService.CheckForUpdatesAsync(force: true, announce: false);
        if (skippedUpdateResult.Status != UpdateCheckStatus.CheckSkipped ||
            forcedUpdateResult.Status != UpdateCheckStatus.UpdateAlreadyStaged ||
            forcedUpdateResult.Version != "9.9.9")
        {
            throw new InvalidOperationException("Manual update forcing did not bypass the daily check correctly.");
        }

        Console.WriteLine("PASS: manual update checks force a new release lookup");

        var failedStatePath = Path.Combine(updateTestRoot, "failed-update-state.json");
        using var failedUpdateService = new UpdateService(
            new Version(0, 1, 0),
            failedStatePath,
            Path.Combine(updateTestRoot, "failed-updates"),
            new FailingUpdateReleaseHandler());
        var firstFailure = await failedUpdateService.CheckForUpdatesAsync(force: true, announce: false);
        var secondFailure = await failedUpdateService.CheckForUpdatesAsync(announce: false);
        if (firstFailure.Status != UpdateCheckStatus.Failed ||
            secondFailure.Status != UpdateCheckStatus.Failed ||
            File.Exists(failedStatePath))
        {
            throw new InvalidOperationException("A failed update check incorrectly suppressed the next automatic retry.");
        }

        Console.WriteLine("PASS: failed update checks retry automatically");
    }
    finally
    {
        try
        {
            if (Directory.Exists(updateTestRoot))
            {
                Directory.Delete(updateTestRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort test directory cleanup.
        }
    }

    Console.WriteLine("Network smoke test passed.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"FAIL: {ex.Message}");
    return 1;
}

sealed class FailingUpdateReleaseHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
    }
}

sealed class FakeUpdateReleaseHandler(byte[] updateBytes, string updateHash) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri?.ToString() ?? "";
        if (url == "https://github.com/VSDeorchis/Magnet/releases/latest")
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("https://github.com/VSDeorchis/Magnet/releases/tag/v9.9.9");
            return Task.FromResult(response);
        }

        if (url.EndsWith("/Magnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(updateBytes)
            });
        }

        if (url.EndsWith("/Magnet.exe.sha256", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(updateHash, Encoding.UTF8, "text/plain")
            });
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
