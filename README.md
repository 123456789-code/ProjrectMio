# ProjectMio · 御坂澪

> **状态：已归档 / 休眠（Archived on 2026-12-01）**
>
> ProjectMio 是我在个人 AI 陪伴与自主 Agent 架构上的一次完整探索，实现了五层记忆衰减、POI 自主活动、真插件化多通道、本地离线托管与原生桌面客户端。
>
> 随着通用大模型能力的演进与交互方式的变化，我决定让御坂澪在这个稳定且完整的节点上正式进入休眠，不再继续追加工程特性。感谢这段开发与陪伴的时光，本仓库将作为只读纪念与技术参考永久保留。

全新的跨平台、真插件化、五层记忆衰减与自主活动框架（C# / .NET 10 / ASP.NET Core / SQLite）。

## 项目结构

- `src/Mio.Core`：核心领域、单库 SQLite + FTS5、五层记忆与衰减整理、POI 自主活动、自然聊天流、16 个宿主原生工具、`IAgentEngine`（DSH-ACP + DeepSeek API）与动态插件加载（零通道耦合）
- `src/Mio.Host`：跨平台（Windows / Linux）ASP.NET Core 宿主（REST + `/api/ws` 实时推送 + 反代 `ForwardedHeaders` + 静态托管 `web/dist`）
- `src/Mio.Desktop`：基于 Avalonia / TKCode.Arc 的原生桌面托盘与聊天客户端（Markdown 渲染、图片灯箱、实时通知与状态/审批抽屉）
- `src/Mio.Channels.QQ`：完全独立的 NapCat/OneBot11 插件（不引用不加载时核心系统 100% 完整运行；严禁 QQ 审批）
- `src/Mio.Channels.Telegram`：独立的 Telegram Bot 长轮询通道插件
- `src/Mio.Plugins.Cloudflare`：Cloudflare Tunnel 公网穿透守护插件
- `src/Mio.Tray`：Windows 托盘守护程序（通过本机回环 HTTP 票据一键打开 WebUI，支持退出码 `75` 自动重启宿主）
- `tests/Mio.Tests`：自动化测试套件（含 FakeClock 遗忘实验、隐私隔离与 Mock OneBot11）
- `web/ui` → `web/dist`：离线 WebUI
- `docs/`：
  - `docs/ARCHITECTURE.md`：架构与数据模型规范
  - `docs/API_CONTRACT.md`：前后端 REST + WebSocket 唯一接口契约
  - `docs/OPUS_FRONTEND_HANDOFF.md`：前端交接指南

## 快速启动

1. 复制 `mio.example.json` 为 `mio.local.json`，按实际路径填写 `DshExecutable`、`DshArguments`、`TerritoryRoot` 等（若暂不启用外部通道，保持 `PluginAssemblies: []`）。
2. 初始化账号（首次运行）：
   ```powershell
   dotnet build ProjectMio.slnx -c Release
   dotnet src/Mio.Host/bin/Release/net10.0/Mio.Host.dll init-root --username root
   dotnet src/Mio.Host/bin/Release/net10.0/Mio.Host.dll init-owner --username wang --display-name Wang
   ```
3. 启动服务：
   - **Windows 桌面托盘**：运行 `src/Mio.Tray/bin/Release/net10.0-windows/Mio.Tray.exe`，双击托盘图标自动打开 WebUI。
   - **Linux / 无桌面服务器**：运行 `dotnet src/Mio.Host/bin/Release/net10.0/Mio.Host.dll run`（配合 `ListenUrl`、`PublicOrigins` 与 `TrustForwardedHeaders: true` 挂载 Nginx / Cloudflare Tunnel）。
4. 如需启用独立通道插件，在 `mio.local.json` 的 `PluginAssemblies` 中填入对应插件 DLL 路径，并配置 `Channels`。

## 验证测试

```powershell
dotnet test ProjectMio.slnx -c Release
```
