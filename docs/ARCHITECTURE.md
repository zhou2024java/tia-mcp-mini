# 架构

Pi（本地 Windows）--stdio JSON-RPC--> tia-mcp-mini --Openness 反射--> 博途 V21
                                            |
                                            +--> 本地源码文件夹（Pi 直接读文件）

## 分层

- `Mcp/` 协议层：手写 JSON-RPC，只实现 initialize/tools/list/tools/call/ping。
- `Tia/` Openness 层：MtaWorker 专用 MTA 线程串行队列，全部调用排队执行；
  Reflect 统一拆异常并翻译常见错误；OpennessLoader 运行时加载西门子程序集。
- `Core/` 基础设施：配置（环境变量）、日志/审计、错误信封、路径白名单、
  manifest 哈希、index 地图、自检。

## 设计原则

1. 工具按动作不按对象，固定 7 个（doctor/connect/status/export_all/search/import_changed/compile），说明书即提示词。
2. 读全部落文件，工具只回摘要和路径，省上下文。
3. 写流水线顺序不可变：算改动 → 备份 → 导入 → 编译 → 失败回滚。
4. 永不下载/在线/启停 CPU，不绕 Know-how 保护与安全密码。
5. 只支持 V21，不引大框架，方便改。

## 已知未验证（真机联调清单）

- Openness 附着/启动签名、ExportAsDocuments/ImportFromDocuments 重载
- F 块 XML 导入与安全登录状态、Project.Archive 签名
- Unified 画面/脚本对象属性名、经典屏画面导出
- 编译结果 Messages 结构

## v0.3 学习来源（只学思路不抄代码）

- 西门子官方 siemens/tia-portal-ai-extensions：simatic-sd 导入查 State、
  session 所有权、threading MTA、licensing 三道门
- rickgaiser/TiaMcp（AGPL）：source tree、manifest 冲突、增量同步
- Czarnak/tia-portal-mcp（MIT）：dryRun 预览、错误分类、响应预算
- BetterTIA/writer（MIT）：xref dependents、F 影响、只读门控
- paurieravila（MIT）：安全分类、no-save、下载根本不实现
- bulaofen0036（MIT）：Doctor 体检
- MCP 官方规范：注解、structuredContent、progress、cancellation

## 真机联调清单（细化）

1. `--selftest` 全绿（无博途）
2. doctor：用户组/Openness 路径逐项 ok
3. 测试项目 connect：授权弹窗、附着不关界面、多项目报错
4. export_all：块/UDT/变量表/监控表/F 块双导/软件单元/HMI/网络，
   index.md 与 xref.md 内容核对，导不出清单如实
5. search 定位变量；改一处 .s7dcl，import_changed dryRun 看 diff
6. 实跑导入：备份生成、编译、保存；故意改错验证回滚提示
7. F 块：未登录安全程序时报错可行动，登录后 XML 导入
8. 只读模式拦截；重复 export 增量同步与覆盖警告
