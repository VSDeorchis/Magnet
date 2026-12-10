using System.IO;
using System.Text.Json;

namespace Magnet.Services;

public sealed class DeviceTrustStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object _sync = new();
    private readonly Dictionary<string, string> _trustedDevices = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _path;

    private DeviceTrustStore(string? path)
    {
        _path = path;
    }

    public static string TrustedDevicesPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Magnet",
        "trusted-devices.json");

    public static DeviceTrustStore LoadDefault()
    {
        var store = new DeviceTrustStore(TrustedDevicesPath);
        store.Load();
        return store;
    }

    public static DeviceTrustStore CreateEphemeralForTests()
    {
        return new DeviceTrustStore(path: null);
    }

    public bool TrustOrValidate(string deviceName, string publicKeyFingerprint)
    {
        if (string.IsNullOrWhiteSpace(deviceName) ||
            deviceName.Length > 128 ||
            string.IsNullOrWhiteSpace(publicKeyFingerprint) ||
            publicKeyFingerprint.Length != 64)
        {
            return false;
        }

        lock (_sync)
        {
            if (_trustedDevices.TryGetValue(deviceName, out var existingFingerprint))
            {
                return string.Equals(existingFingerprint, publicKeyFingerprint, StringComparison.OrdinalIgnoreCase);
            }

            if (_trustedDevices.Values.Any(fingerprint =>
                    string.Equals(fingerprint, publicKeyFingerprint, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            _trustedDevices[deviceName] = publicKeyFingerprint.ToUpperInvariant();
            Save();
            return true;
        }
    }

    private void Load()
    {
        if (_path is null || !File.Exists(_path))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(_path);
            var devices = JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonOptions);
            if (devices is null)
            {
                return;
            }

            foreach (var pair in devices)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                {
                    _trustedDevices[pair.Key] = pair.Value.ToUpperInvariant();
                }
            }
        }
        catch
        {
            // A corrupt trust cache is treated as empty; first-use trust will be re-established automatically.
        }
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temporaryPath = _path + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_trustedDevices, JsonOptions));
            try
            {
                File.Move(temporaryPath, _path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
        catch
        {
            // Trust remains active for this session even if Windows cannot persist it for future launches.
        }
    }
}
