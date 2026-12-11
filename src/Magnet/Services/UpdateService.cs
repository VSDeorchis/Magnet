using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Magnet.Services;

public sealed class UpdateService : IDisposable
{
    public const string ReleaseOwner = "VSDeorchis";
    public const string ReleaseRepository = "Magnet";

    private static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);
    private static readonly TimeSpan LoopInterval = TimeSpan.FromHours(1);
    private const long MaxUpdateBytes = 256L * 1024 * 1024;

    private readonly HttpClient _httpClient;
    private readonly Version _currentVersion;
    private readonly string _statePath;
    private readonly string _updateDirectory;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _checkLock = new(1, 1);
    private readonly object _stateSync = new();
    private Task? _loopTask;
    private string? _announcedVersion;
    private bool _disposed;

    public UpdateService(
        Version currentVersion,
        string? statePath = null,
        string? updateDirectory = null,
        HttpMessageHandler? httpMessageHandler = null)
    {
        _currentVersion = ApplicationInfo.Normalize(currentVersion);
        _statePath = statePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Magnet",
            "update-state.json");
        _updateDirectory = updateDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Magnet",
            "Updates");
        _httpClient = httpMessageHandler is null ? new HttpClient() : new HttpClient(httpMessageHandler);
        _httpClient.Timeout = TimeSpan.FromMinutes(10);
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"Magnet-Updater/{ApplicationInfo.FormatReleaseVersion(_currentVersion)}");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public event EventHandler<UpdateReadyEventArgs>? UpdateReady;

    public void Start()
    {
        if (_loopTask is not null)
        {
            return;
        }

        RemoveInstalledStagedUpdate();
        AnnounceExistingStagedUpdate();
        _loopTask = Task.Run(UpdateLoopAsync);
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(
        CancellationToken cancellationToken = default,
        bool force = false,
        bool announce = true)
    {
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _shutdown.Token);
        var effectiveCancellationToken = linkedCancellation.Token;
        if (!await _checkLock.WaitAsync(0, effectiveCancellationToken))
        {
            return new UpdateCheckResult(UpdateCheckStatus.CheckInProgress);
        }

        try
        {
            var state = LoadState();
            var now = DateTimeOffset.UtcNow;
            if (!force && now - state.LastCheckUtc < CheckInterval)
            {
                return new UpdateCheckResult(UpdateCheckStatus.CheckSkipped);
            }

            var release = await GetLatestReleaseAsync(effectiveCancellationToken);
            if (release is null ||
                !TryParseReleaseVersion(release.TagName, out var latestVersion) ||
                ApplicationInfo.Normalize(latestVersion).CompareTo(_currentVersion) <= 0)
            {
                state.LastCheckUtc = now;
                SaveState(state);
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
            }

            var formattedVersion = ApplicationInfo.FormatReleaseVersion(latestVersion);
            if (string.Equals(state.StagedVersion, formattedVersion, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(state.StagedExecutablePath) &&
                File.Exists(state.StagedExecutablePath))
            {
                state.LastCheckUtc = now;
                SaveState(state);
                if (announce)
                {
                    Announce(formattedVersion);
                }

                return new UpdateCheckResult(UpdateCheckStatus.UpdateAlreadyStaged, formattedVersion);
            }

            var previousStagedExecutable = state.StagedExecutablePath;
            var stagedExecutable = await DownloadVerifiedReleaseAsync(release, latestVersion, effectiveCancellationToken);
            state.LastCheckUtc = now;
            state.StagedVersion = formattedVersion;
            state.StagedExecutablePath = stagedExecutable;
            SaveState(state);
            DeleteSupersededStagedExecutable(previousStagedExecutable, stagedExecutable);
            if (announce)
            {
                Announce(formattedVersion);
            }

            return new UpdateCheckResult(UpdateCheckStatus.UpdateStaged, formattedVersion);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Magnet update check failed: {ex}");
            return new UpdateCheckResult(UpdateCheckStatus.Failed, errorMessage: ex.Message);
        }
        finally
        {
            _checkLock.Release();
        }
    }

    public bool TryInstallStagedUpdateAndRestart()
    {
        var state = LoadState();
        if (string.IsNullOrWhiteSpace(state.StagedVersion) ||
            string.IsNullOrWhiteSpace(state.StagedExecutablePath) ||
            !File.Exists(state.StagedExecutablePath) ||
            !TryParseReleaseVersion(state.StagedVersion, out var stagedVersion))
        {
            return false;
        }

        if (ApplicationInfo.Normalize(stagedVersion).CompareTo(_currentVersion) <= 0)
        {
            return false;
        }

        var targetPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(targetPath) || !IsMagnetProcessExecutable(targetPath))
        {
            return false;
        }

        Directory.CreateDirectory(_updateDirectory);
        var scriptPath = Path.Combine(_updateDirectory, $"install-magnet-{state.StagedVersion}.ps1");
        File.WriteAllText(
            scriptPath,
            BuildInstallScript(state.StagedExecutablePath, targetPath, Environment.ProcessId),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        Process.Start(startInfo);
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shutdown.Cancel();
        _httpClient.Dispose();
        // A manual check may still be completing during application shutdown; leave the
        // synchronization primitives for GC rather than racing their disposal with that task.
    }

    public static bool TryParseReleaseVersion(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        var candidate = tag.Trim();
        if (candidate.StartsWith('v') || candidate.StartsWith('V'))
        {
            candidate = candidate[1..];
        }

        if (candidate.Contains('-', StringComparison.Ordinal))
        {
            return false;
        }

        if (!Version.TryParse(candidate, out var parsed) || parsed is null)
        {
            return false;
        }

        version = ApplicationInfo.Normalize(parsed);
        return true;
    }

    private async Task UpdateLoopAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            try
            {
                await CheckForUpdatesAsync(_shutdown.Token);
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Magnet update check failed: {ex}");
            }

            try
            {
                await Task.Delay(LoopInterval, _shutdown.Token);
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task<GitHubRelease?> GetLatestReleaseAsync(CancellationToken cancellationToken)
    {
        var latestReleaseUri = new Uri($"https://github.com/{ReleaseOwner}/{ReleaseRepository}/releases/latest");
        using var response = await _httpClient.GetAsync(
            latestReleaseUri,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (IsRedirect(response.StatusCode))
        {
            var redirectUri = response.Headers.Location;
            if (redirectUri is not null && !redirectUri.IsAbsoluteUri)
            {
                redirectUri = new Uri(latestReleaseUri, redirectUri);
            }

            return CreateReleaseFromTagUri(redirectUri) ??
                   throw new InvalidDataException("The latest Magnet release redirect is invalid.");
        }

        response.EnsureSuccessStatusCode();
        return CreateReleaseFromTagUri(response.RequestMessage?.RequestUri) ??
               throw new InvalidDataException("The latest Magnet release address is invalid.");
    }

    private static bool IsRedirect(HttpStatusCode statusCode)
    {
        return statusCode is HttpStatusCode.Moved or
            HttpStatusCode.Redirect or
            HttpStatusCode.SeeOther or
            HttpStatusCode.TemporaryRedirect or
            (HttpStatusCode)308;
    }

    private static GitHubRelease? CreateReleaseFromTagUri(Uri? tagUri)
    {
        if (tagUri is null ||
            tagUri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(tagUri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var segments = tagUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var tagSegmentIndex = Array.IndexOf(segments, "tag");
        if (tagSegmentIndex < 0 || tagSegmentIndex + 1 >= segments.Length)
        {
            return null;
        }

        var encodedTag = segments[tagSegmentIndex + 1];
        var tag = Uri.UnescapeDataString(encodedTag);
        var downloadBase = $"https://github.com/{ReleaseOwner}/{ReleaseRepository}/releases/download/{encodedTag}";
        return new GitHubRelease
        {
            TagName = tag,
            Assets =
            [
                new GitHubReleaseAsset
                {
                    Name = "Magnet.exe",
                    BrowserDownloadUrl = $"{downloadBase}/Magnet.exe"
                },
                new GitHubReleaseAsset
                {
                    Name = "Magnet.exe.sha256",
                    BrowserDownloadUrl = $"{downloadBase}/Magnet.exe.sha256"
                }
            ]
        };
    }

    private async Task<string> DownloadVerifiedReleaseAsync(GitHubRelease release, Version version, CancellationToken cancellationToken)
    {
        var executableAsset = release.Assets.FirstOrDefault(asset =>
            string.Equals(asset.Name, "Magnet.exe", StringComparison.OrdinalIgnoreCase));
        var hashAsset = release.Assets.FirstOrDefault(asset =>
            string.Equals(asset.Name, "Magnet.exe.sha256", StringComparison.OrdinalIgnoreCase));
        if (executableAsset is null || hashAsset is null)
        {
            throw new InvalidDataException("The latest Magnet release does not contain Magnet.exe and Magnet.exe.sha256 assets.");
        }

        ValidateDownloadUri(executableAsset.BrowserDownloadUrl);
        ValidateDownloadUri(hashAsset.BrowserDownloadUrl);

        var expectedHash = await DownloadExpectedHashAsync(hashAsset.BrowserDownloadUrl, cancellationToken);
        Directory.CreateDirectory(_updateDirectory);
        var formattedVersion = ApplicationInfo.FormatReleaseVersion(version);
        var targetPath = Path.Combine(_updateDirectory, $"Magnet-{formattedVersion}.exe");
        if (File.Exists(targetPath) &&
            string.Equals(await ComputeSha256Async(targetPath, cancellationToken), expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            return targetPath;
        }

        var temporaryPath = targetPath + ".download";
        try
        {
            await DownloadFileWithLimitAsync(executableAsset.BrowserDownloadUrl, temporaryPath, cancellationToken);
            var actualHash = await ComputeSha256Async(temporaryPath, cancellationToken);
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The downloaded Magnet update did not match its SHA-256 hash.");
            }

            File.Move(temporaryPath, targetPath, overwrite: true);
            return targetPath;
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private async Task<string> DownloadExpectedHashAsync(string hashUrl, CancellationToken cancellationToken)
    {
        var text = await _httpClient.GetStringAsync(hashUrl, cancellationToken);
        var token = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (token is null || token.Length != 64)
        {
            throw new InvalidDataException("The Magnet release hash file is invalid.");
        }

        try
        {
            Convert.FromHexString(token);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("The Magnet release hash file is invalid.", ex);
        }

        return token;
    }

    private async Task DownloadFileWithLimitAsync(string downloadUrl, string targetPath, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = File.Create(targetPath);

        var buffer = new byte[81920];
        long totalBytes = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }

            totalBytes += read;
            if (totalBytes > MaxUpdateBytes)
            {
                throw new InvalidDataException("The Magnet update download is unexpectedly large.");
            }

            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash);
    }

    private static void ValidateDownloadUri(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The Magnet release contains an invalid download URL.");
        }
    }

    private static bool IsMagnetProcessExecutable(string targetPath)
    {
        try
        {
            return string.Equals(
                FileVersionInfo.GetVersionInfo(targetPath).ProductName,
                "Magnet",
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string BuildInstallScript(string sourcePath, string targetPath, int processId)
    {
        string Escape(string value) => value.Replace("'", "''");
        var targetDirectory = Path.GetDirectoryName(targetPath) ?? Environment.CurrentDirectory;

        return $$"""
$ErrorActionPreference = 'Stop'
$source = '{{Escape(sourcePath)}}'
$target = '{{Escape(targetPath)}}'
$targetDirectory = '{{Escape(targetDirectory)}}'
$processId = {{processId}}

while (Get-Process -Id $processId -ErrorAction SilentlyContinue) {
    Start-Sleep -Milliseconds 500
}

$newTarget = "$target.new"
$backupTarget = "$target.backup"
$copied = $false
for ($attempt = 0; $attempt -lt 30; $attempt++) {
    try {
        if (Test-Path -LiteralPath $newTarget) {
            Remove-Item -LiteralPath $newTarget -Force
        }

        Copy-Item -LiteralPath $source -Destination $newTarget -Force
        Copy-Item -LiteralPath $target -Destination $backupTarget -Force
        Move-Item -LiteralPath $newTarget -Destination $target -Force
        Remove-Item -LiteralPath $backupTarget -Force
        $copied = $true
        break
    }
    catch {
        if ((-not (Test-Path -LiteralPath $target)) -and (Test-Path -LiteralPath $backupTarget)) {
            Copy-Item -LiteralPath $backupTarget -Destination $target -Force
        }

        Start-Sleep -Milliseconds 500
    }
}

if (-not $copied) {
    throw 'Magnet could not replace the running executable.'
}

Start-Process -FilePath $target -WorkingDirectory $targetDirectory
""";
    }

    private static void DeleteSupersededStagedExecutable(string? previousPath, string currentPath)
    {
        if (string.IsNullOrWhiteSpace(previousPath) ||
            string.Equals(previousPath, currentPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            if (File.Exists(previousPath))
            {
                File.Delete(previousPath);
            }
        }
        catch
        {
            // A locked superseded download can be removed by a later update cycle.
        }
    }

    private void RemoveInstalledStagedUpdate()
    {
        var state = LoadState();
        if (string.IsNullOrWhiteSpace(state.StagedVersion) ||
            !TryParseReleaseVersion(state.StagedVersion, out var stagedVersion) ||
            ApplicationInfo.Normalize(stagedVersion).CompareTo(_currentVersion) > 0)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(state.StagedExecutablePath) && File.Exists(state.StagedExecutablePath))
        {
            try
            {
                File.Delete(state.StagedExecutablePath);
            }
            catch
            {
                // A locked or inaccessible staged installer can be overwritten by a later update.
            }
        }

        state.StagedVersion = null;
        state.StagedExecutablePath = null;
        SaveState(state);
    }

    private void AnnounceExistingStagedUpdate()
    {
        var state = LoadState();
        if (!string.IsNullOrWhiteSpace(state.StagedVersion) &&
            !string.IsNullOrWhiteSpace(state.StagedExecutablePath) &&
            File.Exists(state.StagedExecutablePath) &&
            TryParseReleaseVersion(state.StagedVersion, out var stagedVersion) &&
            ApplicationInfo.Normalize(stagedVersion).CompareTo(_currentVersion) > 0)
        {
            Announce(state.StagedVersion);
        }
    }

    private void Announce(string version)
    {
        if (string.Equals(_announcedVersion, version, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _announcedVersion = version;
        UpdateReady?.Invoke(this, new UpdateReadyEventArgs(version));
    }

    private UpdateState LoadState()
    {
        lock (_stateSync)
        {
            try
            {
                if (!File.Exists(_statePath))
                {
                    return new UpdateState();
                }

                var json = File.ReadAllText(_statePath);
                return JsonSerializer.Deserialize<UpdateState>(json) ?? new UpdateState();
            }
            catch
            {
                return new UpdateState();
            }
        }
    }

    private void SaveState(UpdateState state)
    {
        lock (_stateSync)
        {
            var directory = Path.GetDirectoryName(_statePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temporaryPath = _statePath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(state));
            try
            {
                File.Move(temporaryPath, _statePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
    }

    private sealed class UpdateState
    {
        public DateTimeOffset LastCheckUtc { get; set; } = DateTimeOffset.MinValue;
        public string? StagedVersion { get; set; }
        public string? StagedExecutablePath { get; set; }
    }

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = "";

        [JsonPropertyName("assets")]
        public List<GitHubReleaseAsset> Assets { get; set; } = [];
    }

    private sealed class GitHubReleaseAsset
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; } = "";
    }
}

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateStaged,
    UpdateAlreadyStaged,
    CheckSkipped,
    CheckInProgress,
    Failed
}

public sealed class UpdateCheckResult(
    UpdateCheckStatus status,
    string? version = null,
    string? errorMessage = null)
{
    public UpdateCheckStatus Status { get; } = status;
    public string? Version { get; } = version;
    public string? ErrorMessage { get; } = errorMessage;
}

public sealed class UpdateReadyEventArgs(string version) : EventArgs
{
    public string Version { get; } = version;
}
