# Changelog

## 0.2.0 - 2026-12-27
- MTA 专用线程串行队列，防 Openness 静默卡死；调用超时带下一步提示
- export_all/import_changed/compile 按 V21 API 写实（未真机验证）
- 路径白名单、manifest 哈希 diff、index.md 地图、审计日志
- 工具注解、统一返回信封、参数校验、协议版本协商
- --selftest 自检、CI 编译检查、examples 与架构文档

## 0.1.0 - 2026-12-26
- MCP stdio 骨架 + 5 工具定义，connect/status 真逻辑
