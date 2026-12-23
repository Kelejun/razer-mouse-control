# Razer 鼠标控制（Razer Mouse Control）

**简体中文** | [English](README.en.md)

轻量级独立的 **WinUI 3** 系统托盘应用，直接通过 Windows HID 监测与控制雷蛇无线鼠标——**无需 Windhawk、无需注入 `explorer.exe`、无需运行 Razer Synapse**。

> 本项目为 [Sewo-98/razer-mouse-control](https://github.com/Sewo-98/razer-mouse-control) 的独立社区分支，已重写为不依赖 Windhawk 的原生 Windows 系统托盘 EXE。

## 功能特性

- **系统托盘电量图标**：动态绘制按电量配色的托盘图标（绿 / 橙 / 红 / 未连接），悬停可查看电量、灵敏度与回报率。
- **WinUI 3 控制面板**：贴近系统托盘的 Desktop Acrylic 亚克力面板，支持查看电量、切换 DPI 档位、在线编辑硬件档位表、切换回报率（125 / 500 / 1000 Hz）及偏好设置。
- **DPI 与低电量 OSD 提示**：无焦点、鼠标穿透、置顶的悬浮提示窗口。
- **直接 HID 协议通信**：兼容 OpenRazer 的 HID feature report 读写与回读校验，无后台服务、无内核驱动。
- **可插拔多语言支持**：内置英文（`en`）与简体中文（`zh-CN`），默认跟随系统语言并可实时切换；新增语言只需在 `Locales/` 目录放入 `<lang>.json`。
- **可扩展设备注册表**：当前已验证支持 **Razer DeathAdder V2 X HyperSpeed**（`VID 0x1532` / `PID 0x009C`），可在 `Models/DeviceModels.cs` 中继续添加新设备型号。
- **轻量化架构**：基于 `.NET 9` 框架依赖模式与 Windows App SDK（`WindowsPackageType=None`），托盘图标采用纯 Win32 GDI32 绘制（不依赖 `System.Drawing.Common`）。

## 运行要求

- Windows 10（19041+）或 Windows 11（x64 / ARM64）
- [.NET 9 Runtime](https://dotnet.microsoft.com/)（开发编译需 .NET 9 SDK）
- Windows App SDK 1.6 Runtime

## 构建方式

请使用 Visual Studio 2022 的 `MSBuild.exe` 进行构建（WinUI 3 的 PRI 资源生成需要此环境）：

```powershell
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" `
  RazerMouseControl.csproj /p:Configuration=Release /p:Platform=x64 /m
```

也可以直接用 Visual Studio 2022 打开 [RazerMouseControl.sln](RazerMouseControl.sln) 并构建 `Release | x64`（或 `ARM64`）。

## 许可证

基于 GPL-3.0-or-later 开源。详见 [LICENSE](LICENSE) 与 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
