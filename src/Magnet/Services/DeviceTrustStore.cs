using System.IO;
using System.Text.Json;

namespace Magnet.Services;

public sealed class DeviceTrustStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly TimeSpan PersistenceLockTimeout = TimeSpan.FromSeconds(2);

    private readonly object _sync = new();
    private readonly Dictionary<string, string> _trustedDevices = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _path;
    private readonly string? _lockPath;

    private DeviceTrustStore(string? path)
    {
        _path = path;
        _lockPath = path is null ? null : path + ".lock";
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

    public static DeviceTrustStore CreatePersistentForTests(string path)
    {
        return new DeviceTrustStore(path);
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
            using var persistenceLock = AcquirePersistenceLock();
            if (_path is not null && persistenceLock is null)
            {
                return false;
            }

            if (persistenceLock is not null)
            {
                MergePersistedDevices();
            }

            if (_trustedDevices.TryGetValue(deviceName, out var existingFingerprint))
            {
                return string.Equals(existingFingerprint, publicKeyFingerprint, StringComparison.OrdinalIgnoreCase);
            }

            string? matchingDeviceName = null;
            foreach (var pair in _trustedDevices)
            {
                if (string.Equals(pair.Value, publicKeyFingerprint, StringComparison.OrdinalIgnoreCase))
                {
                    matchingDeviceName = pair.Key;
                    break;
                }
            }

            if (matchingDeviceName is not null)
            {
                _trustedDevices.Remove(matchingDeviceName);
                _trustedDevices[deviceName] = publicKeyFingerprint.ToUpperInvariant();
                if (persistenceLock is not null)
                {
                    SavePersistedDevices();
                }

                return true;
            }

            _trustedDevices[deviceName] = publicKeyFingerprint.ToUpperInvariant();
            if (persistenceLock is not null)
            {
                SavePersistedDevices();
            }

            return true;
        }
    }

    private void Load()
    {
        foreach (var pair in ReadPersistedDevices())
        {
            _trustedDevices[pair.Key] = pair.Value;
        }
    }

    private void MergePersistedDevices()
    {
        foreach (var pair in ReadPersistedDevices())
        {
            _trustedDevices[pair.Key] = pair.Value;
        }
    }

    private Dictionary<string, string> ReadPersistedDevices()
    {
        var devices = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (_path is null || !File.Exists(_path))
        {
            return devices;
        }

        try
        {
            var json = File.ReadAllText(_path);
            var storedDevices = JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonOptions);
            if (storedDevices is null)
            {
                return devices;
            }

            foreach (var pair in storedDevices)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                {
                    devices[pair.Key] = pair.Value.ToUpperInvariant();
                }
            }
        }
        catch
        {
            // A corrupt trust cache is treated as empty; first-use trust will be re-established automatically.
        }

        return devices;
    }

    private FileStream? AcquirePersistenceLock()
    {
        if (_lockPath is null)
        {
            return null;
        }

        try
        {
            var directory = Path.GetDirectoryName(_lockPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var deadline = DateTime.UtcNow + PersistenceLockTimeout;
            while (true)
            {
                try
                {
                    return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    if (DateTime.UtcNow >= deadline)
                    {
                        return null;
                    }

                    Thread.Sleep(50);
                }
            }
        }
        catch
        {
            return null;
        }
    }

    private void SavePersistedDevices()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            var temporaryPath = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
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
