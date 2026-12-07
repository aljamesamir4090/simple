# Simple

![Simple — GameLoop Beta companion](Assets/README-hero.svg)

<p align="center">
  A lightweight Windows companion for configuring GameLoop Beta and launching PUBG MOBILE.
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: MIT" src="https://img.shields.io/badge/license-MIT-4f8ef7.svg"></a>
  <img alt="Windows" src="https://img.shields.io/badge/platform-Windows-20232a.svg">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512bd4.svg">
  <img alt="WPF" src="https://img.shields.io/badge/UI-WPF-20232a.svg">
</p>

## What it does

Simple keeps the GameLoop controls used most often in one compact desktop app. It reads the installed Beta configuration, lets you review and adjust supported settings, and keeps a backup before writing configuration changes.

| Area | Includes |
| --- | --- |
| **My Games** | PUBG MOBILE entry and GameLoop launch actions |
| **Game** | Resolution presets, render detail, and frame-rate limit |
| **Window** | Emulator width, height, Android display density, and window behavior |
| **Engine** | Available Vulkan and OpenGL choices for the installed Beta build |
| **Overlay** | Optional live performance readout while GameLoop is running |
| **Recovery** | Configuration backups and restore support |

GameLoop Beta owns the emulator and game runtime. Simple applies supported configuration changes for the next launch; it does not replace GameLoop or promise that unsupported engine options will work.

## Build

You need Windows and the .NET 10 SDK with WPF support.

```powershell
git clone https://github.com/aljamesamir4090/simple.git
cd simple
dotnet build Simple.csproj -c Release
```

Run the app with:

```powershell
dotnet run --project Simple.csproj -c Release
```

## First build

The original blank-window milestone is preserved as [`v0.1.0-first-build`](https://github.com/aljamesamir4090/simple/releases/tag/v0.1.0-first-build). The runnable snapshot is also kept in [`artifacts/Simple-first-build.zip`](artifacts/Simple-first-build.zip) and needs the .NET 10 Windows Desktop Runtime.

## License and attribution

Simple's original source code and documentation are available under the [MIT License](LICENSE). Copyright © 2026 **AL JAME SAMIR**. The license allows reuse and redistribution when its copyright and license notice are retained.

Third-party assets have their own terms. See [Third-party notices](THIRD-PARTY-NOTICES.md) for the Lucide icon attribution and PUBG MOBILE artwork notice.
