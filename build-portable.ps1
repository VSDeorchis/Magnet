param(
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $repoRoot "src\Magnet\Magnet.csproj"
$output = Join-Path $repoRoot "publish\$Runtime"

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($null -ne $dotnet) {
    $dotnetExe = $dotnet.Source
}
else {
    $dotnetExe = Join-Path $repoRoot ".dotnet\dotnet.exe"
    if (-not (Test-Path $dotnetExe)) {
        Write-Host "The .NET SDK was not found. Downloading a private SDK copy for this build..."
        $installScript = Join-Path $repoRoot "dotnet-install.ps1"
        Invoke-WebRequest -Uri "https://dot.net/v1/dotnet-install.ps1" -OutFile $installScript
        & $installScript -Channel 8.0 -InstallDir (Join-Path $repoRoot ".dotnet") -NoPath
    }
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
Write-Host ""
Write-Host "Portable executable created:"
Write-Host "  $exe"
Write-Host "Copy Magnet.exe to each office workstation. No installer or separate .NET runtime is required."
