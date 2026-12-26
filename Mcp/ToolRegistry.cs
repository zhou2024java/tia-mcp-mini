using System;
using System.Collections.Generic;
using Zdtx.Core;
using Zdtx.Tia;

namespace Zdtx.Mcp
{
    // 5 个工具，按动作不按对象。说明书当提示词写：何时用、何时不用、返回什么。
    // 内容落本地文件夹，工具只回摘要和路径，Pi 自己读文件，省上下文。
    // 顺序固定，利于客户端缓存。写工具标 destructiveHint，客户端可拦截确认。
    public sealed class ToolRegistry
    {
        private readonly TiaSession _tia;
        public ToolRegistry(TiaSession tia) { _tia = tia; }

        public object[] List()
        {
            return new object[]
            {
                Tool("connect",
                    "连接本机博途 V21。开始任何工作前先调。已打开的博途会被附着；projectPath 可选，给了就打开该项目。返回项目与设备摘要。",
                    Props(("projectPath", "string", "工作目录内 .ap21 项目路径，可选")),
                    readOnly: false, destructive: false),
                Tool("status",
                    "查连接状态与设备清单。connect 超时或不确定状态时调，不要用它代替 export_all 读程序。",
                    null, readOnly: true, destructive: false),
                Tool("export_all",
                    "一次导出全部程序到本地文件夹（含安全程序、触摸屏、报警、硬件摘要）并生成 index.md 地图。读程序前调一次，之后直接读文件，不要逐块调工具。返回目录与统计。",
                    Props(("outDir", "string", "导出目录，默认工作目录下 tia-export")),
                    readOnly: true, destructive: false),
                Tool("import_changed",
                    "把导出文件夹里改过的文件导回项目：备份、导入、编译、失败回滚。只在改完文件后调。永不下载到 PLC。返回改动清单与编译结果。",
                    Props(("dir", "string", "导出目录，默认工作目录下 tia-export")),
                    readOnly: false, destructive: true),
                Tool("compile",
                    "编译当前项目 PLC，只回错误/警告条数与前几条定位。改完先 import_changed，它已含编译；单独验证时才调这个。",
                    null, readOnly: true, destructive: false),
            };
        }

        public string Call(string name, Dictionary<string, object> args)
        {
            args = args ?? new Dictionary<string, object>();
            switch (name)
            {
                case "connect": return _tia.Connect(Str(args, "projectPath"));
                case "status": return _tia.Status();
                case "export_all": return _tia.ExportAll(Str(args, "outDir"));
                case "import_changed": return _tia.ImportChanged(Str(args, "dir"));
                case "compile": return _tia.Compile();
                default:
                    throw new TiaException("未知工具: " + name,
                        "可用工具: connect, status, export_all, import_changed, compile。");
            }
        }

        // 参数校验：类型不对直接报错并告诉正确格式，不让错误进 Openness。
        private static string Str(Dictionary<string, object> args, string key)
        {
            object v;
            if (!args.TryGetValue(key, out v) || v == null) return null;
            var s = v as string;
            if (s == null)
                throw new TiaException("参数 " + key + " 必须是字符串，收到 " + v.GetType().Name + "。",
                    "按工具说明传字符串路径。");
            return s.Trim().Length == 0 ? null : s;
        }

        private static Dictionary<string, object> Props(params (string, string, string)[] items)
        {
            var props = new Dictionary<string, object>();
            foreach (var (n, t, d) in items)
                props[n] = new Dictionary<string, object> { ["type"] = t, ["description"] = d };
            return props;
        }

        private static Dictionary<string, object> Tool(string name, string desc,
            Dictionary<string, object> props, bool readOnly, bool destructive)
        {
            return new Dictionary<string, object>
            {
                ["name"] = name,
                ["description"] = desc,
                ["inputSchema"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = props ?? new Dictionary<string, object>(),
                    ["additionalProperties"] = false
                },
                ["annotations"] = new Dictionary<string, object>
                {
                    ["readOnlyHint"] = readOnly,
                    ["destructiveHint"] = destructive,
                    ["idempotentHint"] = readOnly
                }
            };
        }
    }
}
