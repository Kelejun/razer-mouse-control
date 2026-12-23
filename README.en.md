# Razer Mouse Control

[简体中文](README.md) | **English**

A lightweight standalone **WinUI 3** system tray application for monitoring and controlling wireless Razer mice directly over Windows HID — **no Windhawk, no `explorer.exe` injection, no Razer Synapse required**.

> Independent community fork of [Sewo-98/razer-mouse-control](https://github.com/Sewo-98/razer-mouse-control), rewritten as a standalone Windows tray EXE.

## Features

- **System tray battery indicator**: Dynamic color-coded battery icon (green / orange / red / disconnected) with live hover tooltip.
- **WinUI 3 flyout panel**: Desktop Acrylic panel anchored near the system tray with battery level, active DPI, DPI stage selector, inline hardware stage editor, polling rate selector (125 / 500 / 1000 Hz), and preferences.
- **DPI & low-battery OSD**: Non-activating, click-through topmost notification window.
- **Direct HID protocol**: Verified OpenRazer-compatible HID feature reports (no background service or kernel driver).
- **Drop-in multi-language support**: Ships with English (`en`) and Simplified Chinese (`zh-CN`). Add any new language by placing a `<lang>.json` file in `Locales/`.
- **Extensible device registry**: Currently verified with **Razer DeathAdder V2 X HyperSpeed** (`VID 0x1532`, `PID 0x009C`). Add new profiles in `Models/DeviceModels.cs`.
- **Lightweight**: Framework-dependent `.NET 9` + Windows App SDK (`WindowsPackageType=None`), pure Win32 GDI32 tray icon rendering (no `System.Drawing.Common`).

## Requirements

- Windows 10 (19041+) or Windows 11 (x64 or ARM64)
- [.NET 9 Runtime](https://dotnet.microsoft.com/) (for building: .NET 9 SDK)
- Windows App SDK 1.6 Runtime

## Build

Build with Visual Studio 2022 MSBuild (required for WinUI 3 PRI generation):

```powershell
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" `
  RazerMouseControl.csproj /p:Configuration=Release /p:Platform=x64 /m
```

Or open [RazerMouseControl.sln](RazerMouseControl.sln) in Visual Studio 2022 and build `Release | x64` (or `ARM64`).

## License

GPL-3.0-or-later. See [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
