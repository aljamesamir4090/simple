# Simple

Simple is a small WPF companion for GameLoop Beta. It provides a PUBG MOBILE library view and a compact settings page.

## GameLoop settings

- **Game:** GameLoop Beta's PUBG resolution presets, render detail, and FPS limit. The resolution presets use GameLoop's internal canvas sizes: 856×720, 1280×1080, 1712×1440, and 2352×1984.
- **Window:** width, height, DPI, start fullscreen, match screen aspect ratio, and hide the fullscreen toolbar.
- **Engine:** Vulkan and OpenGL. DirectX and DirectX Lite stay unavailable unless the installed Beta build supports them.

Simple reads the installed GameLoop Beta configuration to show its current values and FPS ceiling. Applying changes requires GameLoop to be fully closed. Before writing, Simple backs up `Configs.db`, then writes the related settings in one transaction for the next GameLoop start.

## Build and run

Requirements: Windows and the .NET 10 SDK with WPF support.

```powershell
dotnet build Simple.csproj -c Release
dotnet run --project Simple.csproj -c Release
```

## First build snapshot

The first blank-window build is preserved by the `v0.1.0-first-build` tag. A runnable framework-dependent build package is in `artifacts/Simple-first-build.zip`; it requires the .NET 10 Windows Desktop Runtime.
