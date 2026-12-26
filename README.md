<div align="center">

# tia-mcp-mini

**让本地 AI 读懂整个博途项目 — 极简 MCP，只支持 V21，5 个工具**
**A minimal MCP server that lets a local AI agent read your entire TIA Portal V21 project**

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![TIA Portal](https://img.shields.io/badge/TIA%20Portal-V21-blue.svg)](https://www.siemens.com/tia-portal)
[![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.8-purple.svg)](https://dotnet.microsoft.com/)
[![MCP](https://img.shields.io/badge/MCP-stdio-green.svg)](https://modelcontextprotocol.io/)
[![Status](https://img.shields.io/badge/status-v0.1%20skeleton-orange.svg)](#项目状态--status)

作者 / Author: **zdtx**

</div>

> [!WARNING]
> **项目状态：v0.1 骨架，尚未在真博途上验证。**
> MCP 协议层与 `connect` / `status` 已实现；`export_all` / `import_changed` / `compile`
> 接口与流水线已定，待真机联调。请勿用于生产项目，先用测试项目。
> **Status: v0.1 skeleton, not yet validated against a real TIA Portal installation.**

---

## 一句话定位 / TL;DR

现成的 TIA Portal MCP 动辄几百个工具，说明书先吃掉一大截上下文；
官方 VCI 导出又不全，触摸屏画面和报警导不出来。
**tia-mcp-mini 只做一件事：一次把整个项目（含安全程序）导出到本地文件夹，
让 AI 读文件、改文件，再把改动导回去编译验证。** 工具只有 5 个，只支持 V21。

Existing TIA Portal MCP servers ship hundreds of tools that burn context before any work starts,
while Siemens' official VCI export misses HMI screens and alarms.
**tia-mcp-mini exports the whole project — safety program included — to a local folder,
lets the agent read and edit files, then imports the changes back with compile verification.**
Five tools. V21 only.

## 架构 / Architecture

```
┌─────────┐   stdio    ┌──────────────────┐   Openness   ┌─────────────────┐
│   Pi    │ ─────────► │  tia-mcp-mini    │ ───────────► │  TIA Portal V21 │
│ (本地AI) │ ◄───────── │  (C# / net48)    │ ◄─────────── │   (博途, 本机)   │
└────┬────┘            └────────┬─────────┘              └─────────────────┘
     │  读 / 改文件              │ 导出全部 / 导入改动
     ▼                          ▼
┌──────────────────────────────────────────────┐
│  本地项目文件夹 (source tree)                  │
│  index.md 地图 · PLC 文本 (.s7dcl) · F 块     │
│  触摸屏画面 · 报警 · 硬件 · manifest 哈希      │
└──────────────────────────────────────────────┘
```

设计原则 / Principles:

- **同机直连** — Pi 与博途装在同一台 Windows 电脑，MCP 走 stdio，不开网络端口
- **读全部** — PLC 程序、安全程序、触摸屏、报警、硬件一次导出，AI 结合上下文看懂程序
- **省上下文** — AI 先读一页纸的项目地图（`index.md`），按需读块；改动只回差异，不逐块调工具
- **只补缺口** — 官方 VCI 能导的用官方格式，MCP 只补它导不出的部分
- **方便好改** — 单进程、手写极简 JSON-RPC、不引大框架；Openness 程序集运行时从本机博途目录动态加载，仓库不含西门子 DLL

## 与现有方案对比 / Comparison

| | 239 工具版 MCP | 官方 VCI 导出 | **tia-mcp-mini** |
|---|---|---|---|
| 工具数量 | ~239 个，说明书占大量上下文 | 无（图形界面操作） | **5 个** |
| 支持版本 | V20 / V21 多版本兼容 | 随博途版本 | **只 V21**，无兼容包袱 |
| PLC 程序导出 | ✅ | ✅ SIMATIC SD 文本 | ✅ 同官方格式 |
| 安全程序 (F 块) | 部分 | 文本可导，写需安全登录 | ✅ 读全部，写走 XML + 安全登录 |
| 触摸屏画面 | ✅ | ❌ 只导全局脚本 | ✅ Openness 直接读（规划） |
| 报警 / 硬件细节 | ✅ | ❌ 不导出 | ✅ 补齐（规划） |
| AI 改完自动导入编译 | ✅ | ❌ 手动 | ✅ 备份→导入→编译→回滚 |
| 下载到 PLC | 部分支持 | 手动 | ❌ **永不**，手动下载 |

## 快速开始 / Quick Start

### 前提 / Prerequisites

- Windows 10/11 64 位
- TIA Portal **V21**（含 Openness 选项），自备正版授权
- .NET Framework 4.8
- 本地 AI 客户端（Pi 或任何支持 stdio 的 MCP 客户端）

### 安装 / Install

1. 把你的 Windows 用户加入本地组 `Siemens TIA Openness`，**注销重新登录**（不重登录不生效，这是最常见的卡点）
2. 编译：

   ```powershell
   dotnet build -c Release
   ```

   或用 Visual Studio 打开 `tia-mcp-mini.csproj`。
3. 博途不在默认目录时，设置环境变量指向 Openness 程序集目录：

   ```powershell
   $env:TIA_V21_PUBLICAPI = "C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48"
   ```

4. 在 Pi 的 `mcp.json` 里注册：

   ```json
   {
     "mcpServers": {
       "tia": {
         "command": "C:\\path\\to\\tia-mcp-mini.exe"
       }
     }
   }
   ```

5. 先在博途里打开项目，再让 AI 调 `connect`。首次连接博途会弹 Openness 授权窗，点允许。

## 工具 / Tools

只有 5 个，说明书刻意写短，上下文占用可忽略。

| 工具 Tool | 作用 Description | 状态 Status |
|---|---|---|
| `connect` | 连接本机博途 V21，可选打开项目 | ✅ 已实现 |
| `status` | 连接状态、当前项目、设备清单 | ✅ 已实现 |
| `export_all` | 一次导出全部到本地文件夹并生成项目地图 | 🚧 接口已定，待真机联调 |
| `import_changed` | 改过的文件导回：备份 → 导入 → 编译 → 失败回滚 | 🚧 接口已定，待真机联调 |
| `compile` | 编译并返回错误 / 警告摘要 | 🚧 接口已定，待真机联调 |

## 安全边界 / Safety

- **只读写离线项目**，永不下载到 PLC/HMI，永不启停 CPU。下载永远由工程师手动完成
- **安全程序可读全部**，AI 能结合上下文理解 F 逻辑；写 F 块走 XML，且必须由用户先在博途里登录安全程序
- Know-how 保护块导不出时如实报错，**不绕过任何保护**
- 写操作流水线顺序固定：备份 → 导入 → 编译 → 失败自动回滚，全程留审计日志
- 首次联调请用**测试项目**，不要拿生产项目试

## 路线图 / Roadmap

- [x] MCP stdio 骨架 + 5 工具定义
- [x] `connect` / `status` 真逻辑（反射调 Openness）
- [ ] `export_all` 真机联调：PLC 文本、F 块、触摸屏、报警、硬件、项目地图
- [ ] `import_changed` 流水线真机联调（备份 / 导入 / 编译 / 回滚）
- [ ] `compile` 结果摘要
- [ ] 测试项目跑通「读全部 → 改一处 → 导回编译」闭环
- [ ] 增量导出（只导改过的块）、交叉引用索引

## FAQ

**为什么只支持 V21？**
多版本兼容是现有方案臃肿的主因。V21 的 SIMATIC Source Documents（S7DCL 文本格式）
能把梯形图、FBD、SCL、DB、UDT 全部文本化，这是本项目成立的前提。只认 V21，代码少一半。

**为什么工具这么少？**
AI 的上下文应该花在读你的程序上，不是读工具说明书。
一次导出全部到文件夹，AI 用读文件和搜索就能看懂项目，不需要几百个专用工具。

**触摸屏画面怎么读？**
经典屏（Comfort/Basic）走 XML 导出，信息完整；Unified 屏没有导出功能，
但 Openness 对象模型全开放，逐个控件直接读、拼成 JSON。两条路都在 `export_all` 里。

**AI 会不会把项目改坏？**
写之前自动备份，导入后编译验证，失败自动回滚。最坏情况是「这次没改成」，
不会把项目改坏。真正不可逆的下载步骤永远手动。

**需要联网吗？**
不需要。Pi、MCP、博途都在同一台电脑，stdio 直连，不开端口。
模型本身走不走云端由你的 Pi 配置决定，与本项目无关。

**这是西门子官方产品吗？**
不是。独立开源项目，与西门子无关。需自备正版博途授权。

## 许可证 / License

[MIT](LICENSE) © zdtx

西门子、SIMATIC、TIA Portal、WinCC、S7 为 Siemens AG 商标。
Siemens, SIMATIC, TIA Portal, WinCC and S7 are trademarks of Siemens AG.
This project is not affiliated with Siemens.
