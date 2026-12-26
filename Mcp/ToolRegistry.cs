using System;
using System.Collections.Generic;
using Zdtx.Core;
using Zdtx.Tia;

namespace Zdtx.Mcp
{
    // 7 个工具，按动作不按对象（学 rickgaiser source tree + Czarnak 少工具批量）。
    // 说明书当提示词写：何时用、何时不用、返回什么。顺序固定利于缓存。
    // 注解写全 readOnly/destructive/idempotent/openWorld + title（MCP 规范）。
    // 只读模式在执行层拦截 import，不靠隐藏工具。
    public sealed class ToolRegistry
    {
        private readonly TiaSession _tia;
        public ToolRegistry(TiaSession tia) { _tia = tia; }

        public object[] List()
        {
            return new object[]
            {
                Tool("doctor", "环境体检",
                    "连不上博途时先调：查 Openness 程序集、用户组、工作目录、连接状态，逐项给修复方法。正常工作流不用调。",
                    null, readOnly: true, destructive: false, idempotent: true),
                Tool("connect", "连接博途",
                    "连接本机博途 V21。开始任何工作前先调。已打开的博途会被附着（不会关你的界面）；projectPath 可选。已有别的项目打开时会报错，不会偷换。返回项目与设备摘要。",
                    Props(("projectPath", "string", "工作目录内 .ap21 项目路径，可选")),
                    readOnly: false, destructive: false, idempotent: true),
                Tool("status", "查状态",
                    "查连接状态、设备清单、队列忙闲。connect 超时或不确定状态时调，不要用它代替 export_all 读程序。",
                    null, readOnly: true, destructive: false, idempotent: true),
                Tool("export_all", "导出全部",
                    "一次导出全部程序到本地文件夹（含安全程序、触摸屏、报警、硬件与网络摘要、软件单元）并生成 index.md 地图与 xref.md。读程序前调一次，之后读文件或用 search，不要逐块调工具。重复导出只同步变化文件，你改过未导入的文件会列出警告。返回目录与统计。",
                    Props(("outDir", "string", "导出目录，默认工作目录下 tia-export，不能是工作目录根")),
                    // 写本地文件并删陈旧文件：非只读、带破坏性，客户端可拦截确认。
                    readOnly: false, destructive: true, idempotent: true),
                Tool("search", "搜代码",
                    "在导出源码树里搜变量名/块名/关键词，只回文件:行号:片段。定位代码先用它，不要逐文件翻。需先 export_all。",
                    Props(("query", "string", "搜索词，必填"),
                          ("dir", "string", "导出目录，可选"),
                          ("limit", "integer", "最多回几处，默认 20，上限钳制")),
                    readOnly: true, destructive: false, idempotent: true),
                Tool("import_changed", "导入改动",
                    "把导出文件夹里改过的文件导回项目：先 dryRun 看 diff 预览，确认后再实跑。实跑顺序：冲突检查、备份、按依赖顺序导入、编译、失败回滚、保存。永不下载到 PLC。F 块改动需先在博途登录安全程序。",
                    Props(("dir", "string", "导出目录，可选"),
                          ("dryRun", "boolean", "true 只预览 diff 不导入，建议先跑"),
                          ("force", "boolean", "项目在博途里已被改动时仍强制导入，默认 false"),
                          ("save", "boolean", "导入编译成功后保存项目，默认 true")),
                    readOnly: false, destructive: true, idempotent: false),
                Tool("compile", "编译",
                    "编译当前项目（PLC 与 HMI），只回错误/警告条数与前几条定位（错误优先）。import_changed 已含编译；单独验证时才调。device 可选指定设备名。",
                    Props(("device", "string", "设备名，可选，默认全部设备")),
                    // 编译会改项目编译状态：非只读。
                    readOnly: false, destructive: false, idempotent: true),
            };
        }

        // 每工具合法参数白名单：拼错（如 dryrun）直接报错列合法键，
        // 不静默忽略——拼错 dryRun 变成实跑导入是事故级误会。
        private static readonly Dictionary<string, string[]> AllowedArgs =
            new Dictionary<string, string[]>
            {
                ["doctor"] = new string[0],
                ["connect"] = new[] { "projectPath" },
                ["status"] = new string[0],
                ["export_all"] = new[] { "outDir" },
                ["search"] = new[] { "query", "dir", "limit" },
                ["import_changed"] = new[] { "dir", "dryRun", "force", "save" },
                ["compile"] = new[] { "device" },
            };

        public string Call(string name, Dictionary<string, object> args)
        {
            args = args ?? new Dictionary<string, object>();
            string[] allowed;
            if (name != null && AllowedArgs.TryGetValue(name, out allowed))
            {
                var unknown = new List<string>();
                foreach (string key in args.Keys)
                    if (Array.IndexOf(allowed, key) < 0) unknown.Add(key);
                if (unknown.Count > 0)
                    throw new TiaException(
                        "工具 " + name + " 不认识参数: " +
                        Text.JoinCapped(unknown) + "。",
                        "合法参数: " + (allowed.Length == 0
                            ? "（无参数）" : string.Join(", ", allowed)) +
                        "。注意大小写，如 dryRun 不是 dryrun。",
                        ErrorCodes.InvalidParams);
            }
            switch (name)
            {
                case "doctor": return _tia.Doctor();
                case "connect": return _tia.Connect(Str(args, "projectPath"));
                case "status": return _tia.Status();
                case "export_all": return _tia.ExportAll(Str(args, "outDir"));
                case "search":
                    return _tia.Search(Str(args, "dir"), Str(args, "query"), Int(args, "limit"));
                case "import_changed":
                    if (Config.ReadOnly && !Bool(args, "dryRun", false))
                        throw new TiaException("只读模式（TIA_MCP_READ_ONLY），禁止导入。",
                            "去掉该环境变量重启服务器，或只用 dryRun 预览。",
                            ErrorCodes.WriteDisabled);
                    return _tia.ImportChanged(Str(args, "dir"),
                        Bool(args, "dryRun", false), Bool(args, "force", false),
                        Bool(args, "save", true));
                case "compile": return _tia.Compile(Str(args, "device"));
                default:
                    throw new TiaException("未知工具: " + name,
                        "可用工具: doctor, connect, status, export_all, search, import_changed, compile。",
                        ErrorCodes.InvalidParams);
            }
        }

        private static string Str(Dictionary<string, object> args, string key)
        {
            object v;
            if (!args.TryGetValue(key, out v) || v == null) return null;
            var s = v as string;
            if (s == null)
                throw new TiaException("参数 " + key + " 必须是字符串，收到 " + v.GetType().Name + "。",
                    "按工具说明传字符串。", ErrorCodes.InvalidParams);
            return s.Trim().Length == 0 ? null : s;
        }

        private static bool Bool(Dictionary<string, object> args, string key, bool fallback)
        {
            object v;
            if (!args.TryGetValue(key, out v) || v == null) return fallback;
            if (v is bool) return (bool)v;
            throw new TiaException("参数 " + key + " 必须是布尔值。",
                "传 true 或 false。", ErrorCodes.InvalidParams);
        }

        private static int Int(Dictionary<string, object> args, string key)
        {
            object v;
            if (!args.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToInt32(v); }
            catch
            {
                throw new TiaException("参数 " + key + " 必须是整数。",
                    "传整数。", ErrorCodes.InvalidParams);
            }
        }

        private static Dictionary<string, object> Props(
            params (string, string, string)[] items)
        {
            var props = new Dictionary<string, object>();
            foreach (var (n, t, d) in items)
                props[n] = new Dictionary<string, object>
                    { ["type"] = t, ["description"] = d };
            return props;
        }

        private static Dictionary<string, object> Tool(string name, string title,
            string desc, Dictionary<string, object> props,
            bool readOnly, bool destructive, bool idempotent)
        {
            return new Dictionary<string, object>
            {
                ["name"] = name,
                ["title"] = title,
                ["description"] = desc,
                ["inputSchema"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = props ?? new Dictionary<string, object>(),
                    ["additionalProperties"] = false
                },
                // 小 outputSchema：机器可读摘要字段稳定，不建模整个工程。
                ["outputSchema"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["ok"] = new Dictionary<string, object> { ["type"] = "boolean" },
                        ["headline"] = new Dictionary<string, object> { ["type"] = "string" },
                        ["code"] = new Dictionary<string, object> { ["type"] = "string" }
                    }
                },
                ["annotations"] = new Dictionary<string, object>
                {
                    ["title"] = title,
                    ["readOnlyHint"] = readOnly,
                    ["destructiveHint"] = destructive,
                    ["idempotentHint"] = idempotent,
                    ["openWorldHint"] = false
                }
            };
        }
    }
}
