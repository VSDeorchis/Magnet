using System.Security.Cryptography;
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
    Console.WriteLine("Network smoke test passed.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"FAIL: {ex.Message}");
    return 1;
}
