# Simple

A separate blank WPF app project. The initial window is a resizable 1280 × 720 WPF window with a custom #000000 title bar and an empty #252525 client area.

## Build and run

Requirements: Windows and the .NET 10 SDK with WPF support.

```powershell
dotnet build Simple.csproj -c Release
dotnet run --project Simple.csproj -c Release
```

## First build snapshot

The first blank-window build is preserved by the `v0.1.0-first-build` tag. A runnable framework-dependent build package is in `artifacts/Simple-first-build.zip`; it requires the .NET 10 Windows Desktop Runtime.
