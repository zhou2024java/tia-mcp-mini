using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Zdtx.Core
{
    // index.md 项目地图：Pi 先读这一页，再按需读块，不全塞上下文。
    // 内容：结构树、文件清单（大小）、块间引用粗扫（文本里出现别的块名）。
    public static class IndexBuilder
    {
        public static string Build(string dir, string projectName, List<string> notes)
        {
            var files = new List<string>();
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                string rel = Manifest.Relative(dir, f);
                if (rel.StartsWith(".")) continue;
                files.Add(rel);
            }
            files.Sort();

            var sb = new StringBuilder();
            sb.AppendLine("# 项目地图: " + projectName);
            sb.AppendLine("导出时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") +
                          "，文件 " + files.Count + " 个。先读本页，再按需读具体块。");
            if (notes != null && notes.Count > 0)
            {
                sb.AppendLine("\n## 导出说明（导不出/降级项）");
                foreach (string n in notes) sb.AppendLine("- " + n);
            }
            sb.AppendLine("\n## 文件清单");
            foreach (string rel in files)
            {
                long kb = new FileInfo(Path.Combine(dir, rel)).Length / 1024;
                sb.AppendLine("- " + rel + " (" + kb + " KB)");
            }
            sb.AppendLine("\n## 块间引用（粗扫，供定位）");
            var names = new List<string>();
            foreach (string rel in files)
                if (rel.EndsWith(".s7dcl")) names.Add(Path.GetFileNameWithoutExtension(rel));
            int shown = 0;
            foreach (string rel in files)
            {
                if (!rel.EndsWith(".s7dcl") || shown >= 200) continue;
                string text;
                try { text = File.ReadAllText(Path.Combine(dir, rel)); } catch { continue; }
                var refs = new List<string>();
                foreach (string n in names)
                    if (n != Path.GetFileNameWithoutExtension(rel) && text.Contains(n)) refs.Add(n);
                if (refs.Count > 0)
                {
                    sb.AppendLine("- " + Path.GetFileNameWithoutExtension(rel) +
                                  " -> " + string.Join(", ", refs));
                    shown++;
                }
            }
            if (shown == 0) sb.AppendLine("- （未扫到跨块引用）");
            string path = Path.Combine(dir, "index.md");
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            return path;
        }
    }
}
