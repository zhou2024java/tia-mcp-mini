using System;
using System.Collections.Generic;

namespace Zdtx.Core
{
    // 导入分类：改动文件先分三类，预览明示，实跑按类处置，绝不静默吞。
    // - Importable：真导回项目（块/UDT 文本、F 块 XML、变量表 XML、经典屏画面 XML）
    // - Skipped：只读生成物（hardware/network/xref/HMI JSON/单独 .s7res 等），
    //   改了也不导入，预览列出跳过；下次 export 会覆盖。
    // - Rejected：有写回诉求但本工具不自动导（监控表、经典屏非画面 XML、
    //   F 块 .s7dcl 文本视图），实跑直接报错停手，先处理再导入。
    // F 块只认 XML 写回：.s7dcl 是可读视图，博途不从它导入 F 块。
    public static class ImportPlan
    {
        public enum Verdict { Importable, Skipped, Rejected }

        public sealed class Item
        {
            public string Rel;
            public Verdict Verdict;
            public string Reason;
        }

        public static List<Item> Classify(List<string> changed,
            Dictionary<string, string> meta)
        {
            var changedSet = new HashSet<string>(changed,
                StringComparer.OrdinalIgnoreCase);
            var items = new List<Item>();
            foreach (string rel in changed)
                items.Add(ClassifyOne(rel, meta, changedSet));
            return items;
        }

        public static Item ClassifyOne(string rel,
            Dictionary<string, string> meta, HashSet<string> changedSet)
        {
            string m;
            string[] parts = meta != null && meta.TryGetValue(rel, out m)
                ? m.Split('|') : new string[0];
            string kind = parts.Length > 1 ? parts[1] : "";
            bool safety = parts.Length > 4 && parts[4] == "F";
            string lower = rel.ToLowerInvariant();
            string file = lower.Substring(lower.LastIndexOf('/') + 1);

            Item Make(Verdict v, string reason) =>
                new Item { Rel = rel, Verdict = v, Reason = reason };

            // 只读生成物：改了跳过并明示。
            if (file == "hardware.md" || file == "network.md" ||
                file == "xref.md" || file == "index.md")
                return Make(Verdict.Skipped, "只读生成物，改动不导入，下次导出覆盖");
            if (kind.StartsWith("hmi-unified") || kind == "hmi-tags" ||
                kind == "hmi-alarms" || kind == "hmi-textlists" ||
                kind == "hmi-connections" ||
                (lower.Contains("/hmi/") &&
                 (lower.EndsWith(".json") || lower.EndsWith(".js"))))
                return Make(Verdict.Skipped,
                    "Unified 屏只读视图（JSON/脚本），改动不导入，请在博途界面改");
            if (lower.EndsWith(".s7res"))
            {
                string pair = rel.Substring(0, rel.Length - 6) + ".s7dcl";
                return Make(Verdict.Skipped, changedSet != null &&
                    changedSet.Contains(pair)
                    ? "资源文件跟随同名 .s7dcl 一起导入，不单独处理"
                    : "单独 .s7res 不导入（须与同名 .s7dcl 一起改）");
            }

            // 明确拒绝：不静默、不假装导入。
            if (kind == "watch" || lower.Contains("/watch/"))
                return Make(Verdict.Rejected,
                    "监控表 XML 只导出不自动导入（导入接收者未验证），" +
                    "请恢复该文件或在博途界面改监控表");
            if (kind.StartsWith("hmi-classic-") && kind != "hmi-classic-screen")
                return Make(Verdict.Rejected,
                    "经典屏非画面 XML（变量/脚本/文本列表）只导出不自动导入，" +
                    "请恢复该文件或在博途界面改");
            if (lower.EndsWith(".s7dcl") && safety && kind == "block")
            {
                string xml = rel.Substring(0, rel.Length - 6) + ".xml";
                if (changedSet != null && changedSet.Contains(xml))
                    return Make(Verdict.Skipped,
                        "F 块只认 XML 写回，文本视图改动以同名 .xml 为准");
                return Make(Verdict.Rejected,
                    "F 块只认 XML 写回：请改同名 .xml（并先在博途登录安全程序），" +
                    ".s7dcl 只是可读视图");
            }

            if (lower.EndsWith(".s7dcl") || lower.EndsWith(".xml"))
                return Make(Verdict.Importable, null);
            return Make(Verdict.Rejected,
                "不支持自动导入的文件类型，请恢复该文件");
        }

        public static List<string> Rels(List<Item> items, Verdict verdict)
        {
            var list = new List<string>();
            foreach (var i in items)
                if (i.Verdict == verdict) list.Add(i.Rel);
            return list;
        }

        // 预览段落：跳过/拒绝逐项列明原因，封顶 30 项。
        public static string Describe(List<Item> items, Verdict verdict,
            string title)
        {
            var lines = new List<string>();
            foreach (var i in items)
                if (i.Verdict == verdict)
                    lines.Add("- " + i.Rel + "（" + i.Reason + "）");
            if (lines.Count == 0) return "";
            return title + " " + lines.Count + " 项:\n" +
                   Text.JoinCapped(lines, "\n");
        }
    }
}
