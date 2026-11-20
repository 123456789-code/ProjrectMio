# ProjectMio · 御坂澪

全新的跨平台、真插件化、五层记忆衰减与自主活动框架（C# / .NET 10 / ASP.NET Core / SQLite）。

## 项目结构

- `src/Mio.Core`：核心领域、单库 SQLite + FTS5、五层记忆与衰减整理、POI 自主活动、自然聊天流、13 个宿主原生工具、`IAgentEngine`（DSH-ACP + DeepSeek API）、动态插件加载与旧版 `FishAgent` 只读迁移器（零 QQ 耦合）
- `src/Mio.Host`：跨平台（Windows / Linux）ASP.NET Core 宿主（REST + `/api/ws` 实时推送 + 反代 `ForwardedHeaders` + 静态托管 `web/dist`）
- `src/Mio.Channels.Qq`：完全独立的 NapCat/OneBot11 插件（不引用不加载时核心系统 100% 完整运行；严禁 QQ 审批）
- `src/Mio.Tray`：Windows 托盘守护程序（通过本机回环 HTTP 票据一键打开 WebUI，支持退出码 `75` 自动重启宿主）
- `tests/Mio.Tests`：自动化测试套件（含 FakeClock 遗忘实验、隐私隔离、Mock OneBot11 与只读迁移哈希检验）
- `web/basic` → `web/dist`：离线基础版 WebUI（Opus 额度恢复后可直接按 `docs/API_CONTRACT.md` 替换 `web/dist/`）
- `docs/`：
  - `docs/ARCHITECTURE.md`：架构与数据模型规范
  - `docs/API_CONTRACT.md`：前后端 REST + WebSocket 唯一接口契约
  - `docs/OPUS_FRONTEND_HANDOFF.md`：Opus 前端交接指南

## 快速启动

1. 复制 `mio.example.json` 为 `mio.local.json`，按实际路径填写 `DshExecutable`、`DshArguments`、`TerritoryRoot` 等（若暂不启用 QQ，保持 `PluginAssemblies: []`）。
2. 初始化账号（首次运行）：
   ```powershell
   dotnet build ProjectMio.slnx -c Release
   dotnet src/Mio.Host/bin/Release/net10.0/Mio.Host.dll init-root --username root
   dotnet src/Mio.Host/bin/Release/net10.0/Mio.Host.dll init-owner --username wang --display-name Wang
   ```
3. （可选）从旧 `FishAgent` 严格只读导入现有人格、记忆、账号与近期对话（绝不写入源目录）：
   ```powershell
   dotnet src/Mio.Host/bin/Release/net10.0/Mio.Host.dll import-fish --source "E:\code\FishAgent\runtime"
   ```
4. 启动服务：
   - **Windows 桌面托盘**：运行 `src/Mio.Tray/bin/Release/net10.0-windows/Mio.Tray.exe`，双击托盘图标自动打开 WebUI。
   - **Linux / 无桌面服务器**：运行 `dotnet src/Mio.Host/bin/Release/net10.0/Mio.Host.dll run`（配合 `ListenUrl`、`PublicOrigins` 与 `TrustForwardedHeaders: true` 挂载 Nginx / Cloudflare Tunnel）。
5. 如需启用独立 QQ 插件，在 `mio.local.json` 的 `PluginAssemblies` 中填入 `Mio.Channels.Qq.dll` 路径，并配置 `Channels.Qq`。

## 验证测试

```powershell
dotnet test ProjectMio.slnx -c Release
```
