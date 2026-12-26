# tia-mcp-mini

极简 MCP 服务器：让本地 Pi 连接西门子 TIA Portal（博途）V21，读全部程序、改得动、省上下文。

作者：zdtx

> 第一版骨架，尚未在真博途上验证。connect/status 是真逻辑，export/import/compile 接口与步骤已定，待真机联调。

## 为什么再造一个

现成的 TIA Portal MCP 动辄几百个工具，光说明书就吃掉一大截上下文，而且多版本兼容全是包袱。
官方 VCI 导出又不全：触摸屏画面、报警导不出来。
tia-mcp-mini 只支持 V21，只补官方缺口，工具只有 5 个。

## 设计

- Pi 装在本地 Windows 电脑，与博途同机，MCP 用 stdio 直连，不开网络端口
- 一次导出全部到本地文件夹（含安全程序），Pi 读文件、搜索，不逐块调工具
- 先给 Pi 一张项目地图（index.md），按需读块，改动只回差异，省上下文
- 写操作：备份 → 导入 → 编译 → 失败回滚。永不下载到 PLC，下载手动
- C# .NET Framework 4.8 单进程，手写极简 JSON-RPC，不引大框架，方便改
- Openness 程序集运行时从本机博途目录动态加载，仓库里不含西门子 DLL

## 工具（5 个）

| 工具 | 作用 |
|---|---|
| connect | 连接本机博途 V21，可选打开项目 |
| status | 连接状态、当前项目、设备清单 |
| export_all | 一次导出全部到本地文件夹并生成地图 |
| import_changed | 改过的文件导回：备份、导入、编译、失败回滚 |
| compile | 编译并返回错误/警告摘要 |

## 安装

前提：Windows 10/11 64 位、博途 V21（含 Openness）、.NET Framework 4.8。

1. 把你的 Windows 用户加入本地组 `Siemens TIA Openness`，注销重新登录
2. 编译：`dotnet build -c Release`（或用 Visual Studio 打开 tia-mcp-mini.csproj）
3. 如博途不在默认目录，设置环境变量 `TIA_V21_PUBLICAPI` 指向
   `C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48`
4. 在 Pi 的 mcp.json 里加：

```json
{
  "mcpServers": {
    "tia": {
      "command": "C:\\path\\to\\tia-mcp-mini.exe"
    }
  }
}
```

5. 先在博途里打开项目，再让 Pi 调 connect。首次连接博途会弹 Openness 授权窗，点允许。

## 安全边界

- 只读写离线项目，永不下载到 PLC/HMI，永不启停 CPU
- 安全程序可读全部；写 F 块走 XML 且需用户先在博途登录安全程序
- Know-how 保护块导不出，如实报错不绕过
- 写前自动备份，编译失败回滚，全程留审计日志

## 路线图

- [x] MCP stdio 骨架 + 5 工具定义
- [x] connect/status 真逻辑（反射调 Openness）
- [ ] export_all 真机联调（PLC 文本、F 块、触摸屏、报警、硬件、地图）
- [ ] import_changed 流水线真机联调
- [ ] compile 结果摘要
- [ ] 在测试项目跑通读全部，再上正式项目

## 许可证

MIT。西门子、SIMATIC、TIA Portal、WinCC、S7 为 Siemens AG 商标，本项目与西门子无关，需自备正版博途。
