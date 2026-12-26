using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Zdtx.Core
{
    // index.md 项目地图 + xref.md 交叉引用（学 BetterTIA WhereUsed / 官方 CrossReferenceService 思路）。
    // 文本粗扫版：块间引用、被谁引用（dependents）、安全块标记、语言识别。
    // Pi 先读地图，改接口前看 dependents 评估影响面，不全塞上下文。
    public static class IndexBuilder
    {
        public static string Build(string dir, string projectName, List<string> notes)
        {
            var files = new List<string>();
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                string rel = Manifest.Relative(dir, f);
                if (Manifest.IsExcluded(rel)) continue;
                files.Add(rel);
            }
            files.Sort();

            var meta = Manifest.LoadMeta(dir);
            var sb = new StringBuilder();
            sb.AppendLine("# 项目地图: " + projectName);
            sb.AppendLine("导出时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") +
                          "，文件 " + files.Count + " 个。先读本页，再按需读具体块；" +
                          "找变量/块用 search 工具，改接口前看 xref.md 的 dependents。");
            if (notes != null && notes.Count > 0)
            {
                sb.AppendLine("\n## 导出说明（导不出/降级项，共 " + notes.Count + " 项）");
                foreach (string n in notes.GetRange(0, Math.Min(notes.Count, 30)))
                    sb.AppendLine("- " + Text.Truncate(n, 200));
                if (notes.Count > 30)
                    sb.AppendLine("- …其余 " + (notes.Count - 30) + " 项省略");
            }
            sb.AppendLine("\n## 文件清单");
            int fileShown = 0;
            foreach (string rel in files)
            {
                if (++fileShown > 500)
                {
                    sb.AppendLine("- …其余 " + (files.Count - 500) +
                                  " 个文件省略，用 search 定位。");
                    break;
                }
                long kb = new FileInfo(Path.Combine(dir, rel)).Length / 1024;
                string tag = "";
                string m;
                if (meta.TryGetValue(rel, out m))
                {
                    var parts = m.Split('|');
                    if (parts.Length >= 5)
                        tag = " [" + parts[1] + "/" + parts[3] +
                              (parts[4] == "F" ? "/安全" : "") + "]";
                }
                sb.AppendLine("- " + rel + " (" + kb + " KB)" + tag);
            }

            // 引用粗扫：正向 + 反向 dependents。
            var names = new List<string>();
            foreach (string rel in files)
                if (rel.EndsWith(".s7dcl")) names.Add(Path.GetFileNameWithoutExtension(rel));
            var forward = new Dictionary<string, List<string>>();
            var dependents = new Dictionary<string, List<string>>();
            foreach (string rel in files)
            {
                if (!rel.EndsWith(".s7dcl")) continue;
                string self = Path.GetFileNameWithoutExtension(rel);
                string text;
                try { text = File.ReadAllText(Path.Combine(dir, rel)); } catch { continue; }
                var refs = new List<string>();
                foreach (string n in names)
                {
                    if (n == self) continue;
                    if (text.IndexOf(n, StringComparison.Ordinal) < 0) continue;
                    refs.Add(n);
                    List<string> dep;
                    if (!dependents.TryGetValue(n, out dep))
                        dependents[n] = dep = new List<string>();
                    if (!dep.Contains(self)) dep.Add(self);
                }
                if (refs.Count > 0) forward[self] = refs;
            }
            sb.AppendLine("\n## 块间引用（粗扫，供定位）");
            int shown = 0;
            foreach (var kv in forward)
            {
                if (shown++ >= 100) break;
                sb.AppendLine("- " + kv.Key + " -> " + Text.JoinCapped(kv.Value, ", ", 10));
            }
            if (shown == 0) sb.AppendLine("- （未扫到跨块引用）");

            // xref.md：dependents + 安全影响面。改块前必看。
            var xb = new StringBuilder();
            xb.AppendLine("# 交叉引用（文本粗扫，非 Openness 语义引用）");
            xb.AppendLine("改接口/重命名前看 dependents；安全块的 dependents 改动要格外小心。");
            xb.AppendLine("未扫到不等于没引用：Know-how 保护块、HMI 绑定、间接寻址不在粗扫内。");
            var keys = new List<string>(dependents.Keys);
            keys.Sort();
            foreach (string k in keys)
                xb.AppendLine("- " + k + " 被引用: " + Text.JoinCapped(dependents[k], ", ", 20));
            if (keys.Count == 0) xb.AppendLine("- （无）");
            Manifest.AtomicWrite(Path.Combine(dir, "xref.md"), xb.ToString());

            string path = Path.Combine(dir, "index.md");
            Manifest.AtomicWrite(path, sb.ToString());
            return path;
        }

        // 语言识别（官方 simatic-sd 技能）：pragma 优先，RUNG wire#=LAD，
        // RUNG 数字=FBD，无 RUNG=SCL。混合块标注 mixed，AI 改前先看。
        public static string DetectLanguage(string s7dclPath)
        {
            try
            {
                string text = File.ReadAllText(s7dclPath);
                bool lad = text.Contains("S7_Language := \"LAD\"") || text.Contains("RUNG wire#");
                bool fbd = text.Contains("S7_Language := \"FBD\"");
                bool scl = text.Contains("S7_Language := \"SCL\"");
                int kinds = (lad ? 1 : 0) + (fbd ? 1 : 0) + (scl ? 1 : 0);
                if (kinds > 1) return "mixed";
                if (lad) return "LAD";
                if (fbd) return "FBD";
                if (scl || !text.Contains("RUNG")) return "SCL";
                return "FBD";
            }
            catch { return "?"; }
        }
    }
}
