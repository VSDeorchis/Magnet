using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Magnet.Services;

public sealed class DeviceIdentity : IDisposable
{
    private const string PersistentKeyName = "MagnetDeviceIdentity";

    private readonly CngKey? _ephemeralPersistedKey;
    private readonly ECDsa _key;
    private readonly X509Certificate2 _certificate;

    private DeviceIdentity(string deviceName, ECDsa key, CngKey? ephemeralPersistedKey)
    {
        DeviceName = deviceName;
        _key = key;
        _ephemeralPersistedKey = ephemeralPersistedKey;
        _certificate = CreateCertificate(key);
        PublicKeyFingerprint = GetPublicKeyFingerprint(_certificate);
    }

    public string DeviceName { get; }
    public string PublicKeyFingerprint { get; }
    public X509Certificate2 Certificate => _certificate;

    public static DeviceIdentity LoadOrCreatePersistent(string keyName = PersistentKeyName)
    {
        CngKey cngKey;
        if (CngKey.Exists(keyName))
        {
            cngKey = CngKey.Open(keyName);
        }
        else
        {
            cngKey = CngKey.Create(
                CngAlgorithm.ECDsaP256,
                keyName,
                new CngKeyCreationParameters
                {
                    ExportPolicy = CngExportPolicies.None,
                    KeyCreationOptions = CngKeyCreationOptions.None,
                    KeyUsage = CngKeyUsages.Signing
                });
        }

        var key = new ECDsaCng(cngKey);
        return new DeviceIdentity(GetLocalDeviceName(), key, ephemeralPersistedKey: null);
    }

    public static DeviceIdentity CreateEphemeralForTests(string deviceName)
    {
        var keyName = $"MagnetTest-{Guid.NewGuid():N}";
        var cngKey = CngKey.Create(
            CngAlgorithm.ECDsaP256,
            keyName,
            new CngKeyCreationParameters
            {
                ExportPolicy = CngExportPolicies.None,
                KeyCreationOptions = CngKeyCreationOptions.None,
                KeyUsage = CngKeyUsages.Signing
            });

        return new DeviceIdentity(deviceName, new ECDsaCng(cngKey), cngKey);
    }

    public string SignPeerId(string peerId)
    {
        var signature = _key.SignData(
            Encoding.UTF8.GetBytes(peerId),
            HashAlgorithmName.SHA256);
        return Convert.ToBase64String(signature);
    }

    public static bool VerifyPeerIdSignature(X509Certificate2 certificate, string peerId, string signature)
    {
        try
        {
            using var publicKey = certificate.GetECDsaPublicKey();
            if (publicKey is null)
            {
                return false;
            }

            return publicKey.VerifyData(
                Encoding.UTF8.GetBytes(peerId),
                Convert.FromBase64String(signature),
                HashAlgorithmName.SHA256);
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static string GetPublicKeyFingerprint(X509Certificate2 certificate)
    {
        using var publicKey = certificate.GetECDsaPublicKey();
        if (publicKey is null)
        {
            throw new InvalidDataException("Magnet device certificates must use ECDSA keys.");
        }

        return Convert.ToHexString(SHA256.HashData(publicKey.ExportSubjectPublicKeyInfo()));
    }

    private static string GetLocalDeviceName()
    {
        return $"{Environment.MachineName}\\{Environment.UserName}";
    }

    private static X509Certificate2 CreateCertificate(ECDsa key)
    {
        var request = new CertificateRequest(
            "CN=Magnet Device",
            key,
            HashAlgorithmName.SHA256);

        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature,
            false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection
            {
                new("1.3.6.1.5.5.7.3.1"),
                new("1.3.6.1.5.5.7.3.2")
            },
            false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));

        return request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(30));
    }

    public void Dispose()
    {
        _certificate.Dispose();
        _key.Dispose();

        if (_ephemeralPersistedKey is not null)
        {
            try
            {
                _ephemeralPersistedKey.Delete();
            }
            catch
            {
                // Test keys are best-effort cleanup only.
            }
        }
    }
}
