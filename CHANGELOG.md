# Changelog

## Unreleased
- 放电脑上就能用：双击 exe 一键准备（自动探测博途 V21 Openness 注册表/各盘默认路径、自动建 exe 旁 tia-work、生成并打印零环境变量 mcp.json）；工作目录默认 exe 旁 tia-work 不再依赖启动目录；全部环境变量改可选覆盖；install.cmd 双击一步（拿 exe 后转交 exe --setup）；INSTALL.md 三行话
- 不再是半成品：build-release.cmd 一键构建（自动找/下载便携 .NET SDK、编译、自检、exe 到 dist）；install.cmd/install.ps1 一键安装（下载 Release exe、检测博途 V21 Openness、生成 mcp.json）；GitHub Actions 打 tag 自动编译发布 exe 到 Release，普通构建也上传 exe artifact；csproj 加 net48 引用程序集包，没装 VS 也能编译；INSTALL.md 大白话三步上手

## 0.4.0 - 2026-12-27
- 官方 V21 签名修正：软件走 GetService<SoftwareContainer>().Software 转型分发；ExportAsDocuments 两参数（目录+无扩展名）查 State/Messages；ImportFromDocuments 改 Blocks/Types 组合接收者、枚举 Siemens.Engineering.SW.ImportDocumentOptions；XML 导入改 Blocks.Import/TagTables.Import/Screens.Import；软件单元改 PlcUnitProvider.UnitGroup.Units+SafetyUnits；经典屏 ScreenFolder.Screens/Folders 递归并补 TagFolder/VBScriptFolder/TextLists XML；备份枚举 ProjectArchivationMode；EnumValue 失败 fail-closed
- 防假成功：export/compile 零软件/零导出/零编译明确报错且不动旧树；compile 用 ErrorCount/WarningCount、device 无匹配报错；导入结果状态白名单
- 导入分类：只读生成物（hardware/network/xref/HMI JSON/单独 .s7res）跳过并预览明示；监控表/经典屏非画面 XML 明确拒绝；F 块只认 XML 写回；按 meta 组路径路由、meta key 真实相对路径、设备找不到 fail-closed（删 FirstPlc 回退）
- 导出同步删陈旧文件，用户改过保留副本到 .backups/stale-* 并警告；Manifest Scan 排除 .backups/.staging/xref.md 及点目录
- 连接健壮：connect 失败回滚可重试、多项目 fail-closed、portal_lost 清状态；MtaWorker 超时/取消任务 Abandoned 不迟到执行；status/doctor 绕队列读快照
- 协议与参数：未知参数白名单校验（dryrun 拼错列合法键）；stdio UTF-8；Progress AsyncLocal；取消集合只跟踪 in-flight；initialize 只回支持版本
- 文件安全：manifest/meta 原子写、损坏报错停手；outDir 禁等于工作目录根
- 注解修正 export/compile 非 readOnly；doctor 真查目录可写、有问题 headline 非 ok；READ_ONLY 支持 true/1；版本统一 0.4.0
- 省上下文：index 摘要截断、search 默认 20 钳上限、dryRun/清单封顶 30、compile 单条截断错误优先、错误消息截断
- 自检扩至 31 项（Scan 排除、未知参数、manifest/meta 损坏、陈旧同步、导入分类、Abandoned 等 P0 回归）

## 0.3.1 - 2026-12-27
- 对照西门子官方 V21 Openness 文档修正：注册表键改官方 21.0 路径、预加载模块化程序集（Step7/Safety/WinCC/WinCCUnified）、枚举跨程序集查找、compile 改走 ICompilable 并覆盖 HMI、doctor 注明 AllowList 版本无关

## 0.3.0 - 2026-12-27
- 新增 doctor（环境体检）与 search（源码树搜索）工具，共 7 个
- import_changed：dryRun diff 预览、冲突检查、依赖顺序导入、查导入结果 State/Messages、保存策略
- export_all：暂存增量同步、软件单元、监控表、HMI 变量/报警/文本列表/连接、网络摘要、meta 映射、.base 基线
- 所有权分离：附着用户博途绝不关闭；多项目 fail-closed；缺产品包/许可证错误透传
- MCP：structuredContent+outputSchema、progress 通知、取消安全点、异步派发、注解写全
- 错误分类 code、只读模式、JSONL 审计、xref.md 交叉引用、语言识别

## 0.2.0 - 2026-12-27
- MTA 专用线程串行队列，防 Openness 静默卡死；调用超时带下一步提示
- export_all/import_changed/compile 按 V21 API 写实（未真机验证）
- 路径白名单、manifest 哈希 diff、index.md 地图、审计日志
- 工具注解、统一返回信封、参数校验、协议版本协商
- --selftest 自检、CI 编译检查、examples 与架构文档

## 0.1.0 - 2026-12-26
- MCP stdio 骨架 + 5 工具定义，connect/status 真逻辑
