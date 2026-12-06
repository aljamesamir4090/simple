# Simple

A separate blank WPF app project. The initial window is a normal resizable Windows window sized to 1280 × 720, with an empty white client area.

## Build and run

Requirements: Windows and the .NET 10 SDK with WPF support.

```powershell
dotnet build Simple.csproj -c Release
dotnet run --project Simple.csproj -c Release
```

## First build snapshot

The first blank-window build is preserved by the `v0.1.0-first-build` tag. A runnable framework-dependent build package is in `artifacts/Simple-first-build.zip`; it requires the .NET 10 Windows Desktop Runtime.
