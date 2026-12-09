<p align="center">
  <img src="Callspire.Desktop/Assets/icon.png" width="88" height="88" alt="Callspire app icon">
</p>

<h1 align="center">Callspire Softphone</h1>

<p align="center">
  SIP and WebRTC calling for Windows and macOS, with MikoPBX and Kommo integration.
</p>

<p align="center">
  <a href="https://github.com/Intteger157/Callspire-softphone/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/Intteger157/Callspire-softphone?label=Release"></a>
  <a href="https://github.com/Intteger157/Callspire-softphone/actions/workflows/build.yml"><img alt="Build status" src="https://github.com/Intteger157/Callspire-softphone/actions/workflows/build.yml/badge.svg"></a>
</p>

## Download

Open the [latest release](https://github.com/Intteger157/Callspire-softphone/releases/latest) and download the asset for your platform.

| Platform | Asset | Installation |
| --- | --- | --- |
| Windows x64 | `Callspire-<version>-win-x64-setup.exe` | Run the installer. Microsoft Edge WebView2 Runtime is required. |
| Windows ARM64 | `Callspire-<version>-win-arm64-setup.exe` | Run the ARM64 installer. Microsoft Edge WebView2 Runtime is required. |
| macOS 12+ · Apple silicon | `Callspire-<version>-macos-arm64-unsigned.zip` or `.dmg` | Copy `Callspire.app` to Applications before launching. |
| macOS 12+ · Intel | `Callspire-<version>-macos-x64-unsigned.zip` or `.dmg` | Copy `Callspire.app` to Applications before launching. |

The Windows installers include the .NET runtime. The FFmpeg option is selected by default for mixing SIP recordings and converting call recordings. Clear it to skip installing FFmpeg. Without an existing FFmpeg installation, calls still work and recordings may remain in PCM or WebM. For macOS packaging details, see the [macOS guide](Callspire.Mac/README.md).

## Features

- **Calling** over SIP (G.711, G.722 and Opus) or WebRTC with WSS and TURN.
- **Call history and recordings** for reviewing inbound and outbound calls, with detailed call statistics.
- **Audio controls** for selecting your microphone and speakers, with acoustic echo cancellation.
- **PBX and CRM integration** for MikoPBX call history, Caller ID selection, click-to-call and Kommo call logging.
- **Call reporting** through PBX Gateway. With an updated gateway, Callspire reports operator-initiated hangups and declines for Excel and CSV exports. The gateway calculates wait and talk time from MikoPBX call records.
- **App updates** are checked through GitHub Releases. Callspire verifies the GitHub SHA-256 digest before running a Windows installer.

## Development

Windows uses .NET 10 LTS, WPF and WebView2. macOS uses SwiftUI and WKWebView. Both macOS packages include the self-contained .NET 10 LTS telephony service. Both platforms use SIPSorcery 10.0.21.

| Project | Role |
| --- | --- |
| [Callspire.Core](Callspire.Core/) | SIP, WebRTC and shared services |
| [Callspire.AppHost](Callspire.AppHost/) | Shared application controller and call view models |
| [Callspire.Desktop](Callspire.Desktop/) | Windows desktop app |
| [Callspire.Mac](Callspire.Mac/) and [Callspire.Service](Callspire.Service/) | macOS desktop app and telephony sidecar |
| [WebRtcClient](WebRtcClient/) | Shared WebRTC engine |

**Windows** requires the .NET 10 SDK and WebView2 Runtime.

```powershell
.\build.ps1 -Target windows
.\build.ps1 -Target windows -Publish
```

**macOS** requires the .NET 10 SDK, Xcode 15 or later, and [XcodeGen](https://github.com/yonaskolb/XcodeGen).

```bash
./build.sh macos --publish
```

[GitHub Actions](https://github.com/Intteger157/Callspire-softphone/actions) builds both platforms. A version tag publishes installers and macOS packages to [Releases](https://github.com/Intteger157/Callspire-softphone/releases). See the [version and release guide](VERSION_GUIDE.md).

## Related projects

| Project | What it provides |
| --- | --- |
| [Callspire PBX Gateway](https://github.com/Intteger157/Callspire-PBX-Gateway) | MikoPBX integration, call records, dashboards and Kommo synchronization |
| [Callspire Web Softphone](https://github.com/Intteger157/Callspire-web-softphone) | Browser-based softphone served by the gateway |
| [Callspire Gateway for MikoPBX](https://github.com/Intteger157/Callspire.Gateway-for-MikoPBX) | Linux installer for MikoPBX, the gateway and the web softphone |
