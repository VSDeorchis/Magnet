param(
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $repoRoot "src\Magnet\Magnet.csproj"
$output = Join-Path $repoRoot "publish\$Runtime"

function Test-DotNetSdk {
    param([string]$Path)

    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path $Path)) {
        return $false
    }

    $sdkLines = & $Path --list-sdks 2>$null
    $compatibleSdks = @($sdkLines | Where-Object {
        if ($_ -match '^(\d+)\.') {
            [int]$Matches[1] -ge 8
        }
        else {
            $false
        }
    })
    return $LASTEXITCODE -eq 0 -and $compatibleSdks.Count -gt 0
}

$dotnetExe = $null
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($null -ne $dotnet -and (Test-DotNetSdk $dotnet.Source)) {
    $dotnetExe = $dotnet.Source
}

if ($null -eq $dotnetExe) {
    $dotnetExe = Join-Path $repoRoot ".dotnet\dotnet.exe"
    if (-not (Test-DotNetSdk $dotnetExe)) {
        Write-Host "The .NET SDK was not found. Downloading a private SDK copy for this build..."
        $installScript = Join-Path $repoRoot "dotnet-install.ps1"
        Invoke-WebRequest -Uri "https://dot.net/v1/dotnet-install.ps1" -OutFile $installScript -UseBasicParsing
        & $installScript -Channel 8.0 -InstallDir (Join-Path $repoRoot ".dotnet") -NoPath
    }
}

if (-not (Test-DotNetSdk $dotnetExe)) {
    throw "A .NET 8 SDK is required to compile Magnet, but only a runtime or no .NET installation was found."
}

Write-Host "Publishing Magnet as a self-contained single-file executable..."
& $dotnetExe publish $project `
    --configuration Release `
    --runtime $Runtime `
    --self-contained true `
    --output $output `
    --nologo `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:UseAppHost=true

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$exe = Join-Path $output "Magnet.exe"
$hash = (Get-FileHash -Algorithm SHA256 $exe).Hash.ToUpperInvariant()
$hashFile = "$exe.sha256"
Set-Content -Path $hashFile -Value $hash -NoNewline -Encoding ascii

Write-Host ""
Write-Host "Portable executable created:"
Write-Host "  $exe"
Write-Host "SHA-256 release manifest created:"
Write-Host "  $hashFile"
Write-Host "Copy Magnet.exe to each office workstation. No installer or separate .NET runtime is required."
