using System;
using System.Collections.Generic;
using Zdtx.Tia;

namespace Zdtx.Mcp
{
    // 5 个工具，按动作不按对象。说明书刻意写短，省 Pi 的上下文。
    // 内容落本地文件夹，工具只回摘要和路径，Pi 自己读文件。
    public sealed class ToolRegistry
    {
        private readonly TiaSession _tia;
        public ToolRegistry(TiaSession tia) { _tia = tia; }

        public object[] List()
        {
            return new object[]
            {
                Tool("connect", "连接本机博途 V21（附着已打开的实例或启动）。可选 projectPath 打开项目。",
                    Props(("projectPath", "string", "项目 .ap21 路径，可选"))),
                Tool("status", "查连接状态：博途是否运行、当前项目、设备清单。"),
                Tool("export_all", "一次导出全部到本地文件夹：PLC 块/DB/UDT/变量表（含安全程序 F 块文本+XML）、触摸屏画面、报警、硬件摘要，并生成 index.md 地图。返回文件夹路径和统计。",
                    Props(("outDir", "string", "导出目录，默认 ./tia-export"))),
                Tool("import_changed", "把导出文件夹里改过的文件导回项目：先备份，再导入，再编译，失败回滚。返回改动清单和编译结果。",
                    Props(("dir", "string", "导出目录，默认 ./tia-export"))),
                Tool("compile", "编译当前项目 PLC，返回错误/警告摘要（条数+前几条定位）。"),
            };
        }

        public string Call(string name, Dictionary<string, object> args)
        {
            switch (name)
            {
                case "connect": return _tia.Connect(Str(args, "projectPath"));
                case "status": return _tia.Status();
                case "export_all": return _tia.ExportAll(Str(args, "outDir") ?? "tia-export");
                case "import_changed": return _tia.ImportChanged(Str(args, "dir") ?? "tia-export");
                case "compile": return _tia.Compile();
                default: throw new ArgumentException("unknown tool: " + name);
            }
        }

        private static string Str(Dictionary<string, object> args, string key)
        {
            return args.ContainsKey(key) ? args[key] as string : null;
        }

        private static Dictionary<string, object> Props(params (string, string, string)[] items)
        {
            var props = new Dictionary<string, object>();
            foreach (var (n, t, d) in items)
                props[n] = new Dictionary<string, object> { ["type"] = t, ["description"] = d };
            return props;
        }

        private static Dictionary<string, object> Tool(string name, string desc,
            Dictionary<string, object> props = null)
        {
            return new Dictionary<string, object>
            {
                ["name"] = name,
                ["description"] = desc,
                ["inputSchema"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = props ?? new Dictionary<string, object>()
                }
            };
        }
    }
}
