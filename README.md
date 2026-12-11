# Magnet

**MRI Appointment Gateway & Network Exchange Tool**

Magnet is a serverless, LAN-only office messaging app for Windows. It is inspired by AOL Instant Messenger: a compact always-on-top window with a user roster, presence lights, scrolling messages, emoji insertion, and MRI workflow shortcuts.

## What it does

- Discovers other Magnet users on the local office network without a server
- Shows each detected user with an online/offline status light and a stable per-user color shared by the roster, chat bubbles, message headers, and scan-status cards
- Supports messages to **Everyone** or to one selected user
- Authenticates devices without passwords using a persistent device certificate and mutual TLS 1.2/1.3
- Shows date and time with every message, plus a live relative caption such as “5 minutes ago”
- Inserts a labeled date divider at midnight when Magnet remains open overnight
- Includes an emoji picker; image/file transfer is intentionally not included
- Keeps messages only in memory: closing Magnet permanently discards the conversation
- Starts with an empty message area every time
- Matches the Windows light or dark app theme automatically
- Optional MRI Tech shortcuts:
  - **Ready for next patient** — prominent amber alert requiring recipient acknowledgment
  - **In magnet**
  - **ETA** — prompts for remaining scan minutes and shows a dedicated **Scan status** countdown card on sender and recipient screens instead of a chat bubble; cards appear two per row with the sender/machine name, a newer delivered ETA replaces that machine's card, and each card disappears when its countdown reaches zero
- Tracks acknowledgments on the sender's copy of a “Ready for next patient” message
- Can dock to the right screen edge as a Windows AppBar so other maximized windows leave space for it; the window can also be resized down to a narrower compact layout
- Checks GitHub Releases once per day for verified automatic updates; the **⋯** menu also has **Check for Updates** for an immediate check
- Optionally starts automatically when the Windows user signs in

## Running the portable app

1. Copy `Magnet.exe` to each Windows workstation.
2. Double-click `Magnet.exe`; no installer, server, or separate .NET runtime is required.
3. If Windows Firewall prompts for access, allow Magnet on **Private networks**.
4. On first launch, enter the display name coworkers should see when prompted. Magnet saves it on that machine and does not ask again; it can be changed later in Preferences.
5. Run one copy per Windows session. Launching Magnet again activates the existing window instead of opening a duplicate.
6. Keep all workstations on the same office LAN/broadcast domain. Magnet currently uses IPv4 broadcast and multicast discovery.

When no other clients are reachable, the roster reports **“No other users detected online.”**

## Startup, appearance, docking, and About

Magnet briefly shows a branded splash screen with the logo, MAGNET name, full acronym expansion, and copyright attribution before opening the chat window. Its light and dark colors follow the Windows app theme and update when that theme changes.

By default, Magnet docks to the right edge of the screen using Windows' AppBar mechanism. Windows reserves that strip of workspace, so other windows maximize beside Magnet instead of covering it. Drag Magnet's left edge to narrow the docked window, or open Preferences and clear **Dock to the right edge and reserve space for Magnet** to use Magnet as a movable floating window instead. Preferences also includes **Start Magnet automatically when I sign in to Windows**, which uses the current user's Windows startup registration and does not require administrator rights.

The title-bar **⋯** menu opens **About Magnet**, which shows the version, the full “MRI Appointment Gateway & Network Exchange Tool” name, developer attribution, and copyright year. The same menu contains **Check for Updates**, which bypasses the once-daily automatic-check interval and reports the result in the conversation.

## Automatic updates

Magnet checks `VSDeorchis/Magnet` GitHub Releases at most once every 24 hours. When a newer stable release exists, Magnet:

1. Downloads `Magnet.exe` and `Magnet.exe.sha256` over HTTPS
2. Verifies the executable against its SHA-256 hash
3. Stages the verified executable under `%LOCALAPPDATA%\Magnet\Updates`
4. Automatically replaces the running executable and restarts Magnet the next time the user closes Magnet

Update checks transmit no chat or patient information. The repository must remain public because private GitHub release assets cannot be downloaded without embedding credentials in the app.

To publish an update:

1. Increment `Version`, `AssemblyVersion`, and `FileVersion` in `src/Magnet/Magnet.csproj`
2. Run `powershell -ExecutionPolicy Bypass -File .\build-portable.ps1`
3. Create a GitHub Release with tag `vX.Y.Z` matching the project version
4. Upload exactly these two assets from `publish\win-x64`: `Magnet.exe` and `Magnet.exe.sha256`

Prerelease tags are ignored.

## Compiling Magnet

Only the build machine needs the .NET SDK; office workstations do **not** need .NET installed.

### Automated build

From a PowerShell prompt in the repository:

```powershell
powershell -ExecutionPolicy Bypass -File .\build-portable.ps1
```

The script uses an installed .NET 8 SDK when available, otherwise downloads a private SDK copy into the ignored `.dotnet` folder. Output is written to:

```text
publish\win-x64\Magnet.exe
```

### Manual build

Install the .NET 8 SDK, then run:

```powershell
dotnet publish .\src\Magnet\Magnet.csproj `
  --configuration Release `
  --runtime win-x64 `
  --self-contained true `
  --output .\publish\win-x64 `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:UseAppHost=true
```

## Network design

- UDP port **47474**: presence announcements by IPv4 broadcast and multicast
- TCP port **47475**: preferred peer messaging port; if already occupied, Magnet chooses another local port and advertises it in presence announcements
- Peers connect directly to one another; there is no central message server
- Chat frames are transmitted only after a TLS session is established
- Each workstation silently creates a persistent ECDSA device key in the Windows user key store on first launch; no user login or password is required
- TLS certificates are self-signed from that device key and regenerated at startup; the stable public-key fingerprint identifies the device
- Devices authenticate each other with mutual TLS. Magnet uses automatic trust-on-first-use and stores trusted device fingerprints in `%APPDATA%\Magnet\trusted-devices.json`
- Presence announcements contain only the display name, pseudonymous device-key fingerprint, ephemeral peer ID, port, and feature flag—not message content or Windows account names

## Privacy and HIPAA-aligned behavior

Magnet implements these technical safeguards:

- LAN-only peer-to-peer messaging; chat content never uses a cloud service or internet connection
- Mutual TLS device authentication and encryption for chat messages in transit
- No message database, log file, export, cache, or disk persistence
- Message memory is discarded when the window closes or the workstation/process stops
- Only preferences, device trust metadata, update metadata, and the optional per-user Windows startup registration are saved, at `%APPDATA%\Magnet\preferences.json`, `%APPDATA%\Magnet\trusted-devices.json`, `%APPDATA%\Magnet\update-state.json`, and the standard `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` startup key

Important limits:

- This software alone cannot make an office HIPAA compliant. HIPAA compliance also requires workstation access controls, operating-system patching, physical/network security, workforce policies, risk analysis, and operational procedures.
- Anyone using Magnet can choose their own display name. Treat the roster as a convenience, not a strong identity system.
- Automatic trust-on-first-use does not require approval clicks, but it cannot protect against an unauthorized device that is already active during the very first contact. It does prevent a trusted device name from later being reused with a different key.
- Automatic update checks contact GitHub over the internet. They contain no message or patient content, but offices that prohibit internet access should firewall that traffic and update Magnet manually.
- Magnet cannot prevent screenshots, photographs, copying text, or a recipient repeating a message verbally.

## Development validation

Run the two-peer local network smoke test with:

```powershell
dotnet run --project .\tests\Magnet.NetworkSmoke\Magnet.NetworkSmoke.csproj
```

It starts two in-process peers, verifies LAN discovery, sends encrypted workflow messages including scan ETA metadata, and verifies the acknowledgment and update-staging paths.

## Project layout

```text
src/Magnet/                 WPF application
tests/Magnet.NetworkSmoke/  local two-peer networking smoke test
build-portable.ps1          one-command self-contained executable build
publish/                    generated output (not committed)
```
