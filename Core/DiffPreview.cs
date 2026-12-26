using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Zdtx.Core
{
    // diff 预览（学 Czarnak dryRun / rickgaiser dry-run）：import 前先看改了什么。
    // 基线是 export_all 时存的 .base/ 副本；只回每文件增删行数与前几行变化。
    public static class DiffPreview
    {
        public static void SaveBase(string dir)
        {
            string baseDir = Path.Combine(dir, ".base");
            if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true);
            foreach (string rel in Manifest.Scan(dir).Keys)
            {
                string dst = Path.Combine(baseDir, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar)), dst, true);
            }
        }

        public static string Preview(string dir, List<string> changed)
        {
            var sb = new StringBuilder();
            int shown = 0;
            foreach (string rel in changed)
            {
                if (++shown > Text.MaxListItems)
                {
                    sb.AppendLine("…其余 " + (changed.Count - Text.MaxListItems) +
                                  " 个文件省略，先导入这一批或缩小改动范围。");
                    break;
                }
                string cur = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                string old = Path.Combine(dir, ".base",
                    rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(old))
                {
                    sb.AppendLine("- " + rel + "（新增文件，将创建新对象）");
                    continue;
                }
                var oldLines = new HashSet<string>(File.ReadAllLines(old));
                var newLines = new HashSet<string>(File.ReadAllLines(cur));
                int added = 0, removed = 0;
                var samples = new List<string>();
                foreach (string l in newLines)
                    if (!oldLines.Contains(l))
                    {
                        added++;
                        if (samples.Count < 3 && l.Trim().Length > 0)
                            samples.Add("    + " + Truncate(l.Trim()));
                    }
                foreach (string l in oldLines)
                    if (!newLines.Contains(l)) removed++;
                sb.AppendLine("- " + rel + "（+" + added + " / -" + removed + " 行）");
                foreach (string s in samples) sb.AppendLine(s);
            }
            return sb.ToString().TrimEnd();
        }

        private static string Truncate(string s) =>
            s.Length > 120 ? s.Substring(0, 120) + "…" : s;
    }
}
