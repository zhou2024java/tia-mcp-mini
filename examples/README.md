# 示例

- `mcp.json`：Pi 的 MCP 配置片段。把 exe 路径和工作目录改成你的，
  项目副本放进工作目录（路径白名单只允许工作目录内）。
- 联调顺序：先跑 `tia-mcp-mini.exe --selftest`，再在博途打开测试项目，
  让 Pi 依次调 connect → export_all，检查导出目录的 index.md。
