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

1. 工具按动作不按对象，固定 5 个，说明书即提示词。
2. 读全部落文件，工具只回摘要和路径，省上下文。
3. 写流水线顺序不可变：算改动 → 备份 → 导入 → 编译 → 失败回滚。
4. 永不下载/在线/启停 CPU，不绕 Know-how 保护与安全密码。
5. 只支持 V21，不引大框架，方便改。

## 已知未验证（真机联调清单）

- Openness 附着/启动签名、ExportAsDocuments/ImportFromDocuments 重载
- F 块 XML 导入与安全登录状态、Project.Archive 签名
- Unified 画面/脚本对象属性名、经典屏画面导出
- 编译结果 Messages 结构
