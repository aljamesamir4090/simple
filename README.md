# Simple

![Simple — GameLoop Beta companion](Assets/README-hero.svg)

<p align="center">
  A clean, zero-injection Windows companion for GameLoop Beta v7.0 and PUBG MOBILE.
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: MIT" src="https://img.shields.io/badge/license-MIT-4f8ef7.svg"></a>
  <img alt="Windows" src="https://img.shields.io/badge/platform-Windows-20232a.svg">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512bd4.svg">
  <img alt="WPF" src="https://img.shields.io/badge/UI-WPF-20232a.svg">
</p>

## What it does

Simple brings every essential GameLoop Beta v7.0 control, recovery vault, and troubleshooting tool into one lightweight desktop app — with **zero background ADB**, **zero DLL injection**, and automatic backups before every write.

| Area | Includes |
| --- | --- |
| **My Games (Mission Control)** | PUBG MOBILE & Android Settings launcher, live GfxStream Vulkan health badge, GPU Crash Guard pill, Live Keys (`F8`) & safe audio-friendly `Close TAC Safely` |
| **Game & Window** | Resolution presets (`Auto` / `720p`–`4K`), render detail, FPS cap, window size, DPI, and fullscreen behavior |
| **Audio (Live Zero-Crack)** | Live per-app Output (Speakers / Headset / FxSound) & Input (Microphone) switcher for GameLoop via Windows Core Audio `AudioPolicyConfig` with Zero-Pop cosine fade crossfade, auto-routing on every launch/reconnect, live GameLoop volume/mute, and optional `audiodg.exe` Anti-Crack priority boost |
| **PUBG Graphics (Offline)** | Pure C# offline `data.vhd` (`ext4`) `Active.sav` Combat & Lobby Graphics/FPS/Style editor with protected `[ORIGINAL]` backup & size-safe restore, plus collapsible `UserCustom.ini` & Android 13 Game Mode drawers |
| **Keymapping & Live Overlay** | Smart Keymap Troubleshooter (Heavy Mouse fix, Dual-Mode Vehicle WASD for both Joystick & Up/Down buttons, Horse joystick calibration), Hybrid Old+Beta Merge, portable `.simplekeymap.json` Profile Library, and **Live Keymap Overlay (`F8`)** with hidden vehicle button display & drag-to-edit |
| **Engine & GPU Crash Guard** | GfxStream/Vulkan fallback detector & 1-click registry repair, Windows GPU Stability Guard (MPO Off, AMD ULPS Off, 10s TDR, Fast Startup Off + live Event Log crash viewer), and physical-core-capped VM CPU/RAM settings |
| **Frame Generation (v5)** | DirectX 11 decoupled optical-flow motion interpolation layer (2×/3×/4×, CAS sharpen, self-capture dedup, non-blocking pacing) |
| **Overlay, Streaming & Storage** | Telemetry/Split overlay, OBS/Discord borderless Streamer Mode, WAL-safe `Configs.db` backup/restore vault, and safe cache/log cleaner |

## Build

Requires Windows and the .NET 10 SDK with WPF support.

```powershell
git clone https://github.com/aljamesamir4090/simple.git
cd simple
dotnet build Simple.csproj -c Release
```

## License and attribution

Simple's original source code and documentation are available under the [MIT License](LICENSE). Copyright © 2026 **AL JAME SAMIR**.
Third-party assets have their own terms. See [Third-party notices](THIRD-PARTY-NOTICES.md).
