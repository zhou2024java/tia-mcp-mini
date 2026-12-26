# Changelog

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
