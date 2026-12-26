using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Zdtx.Core
{
    // 代码搜索（学 BetterTIA FindInCode）：在导出源码树里 grep，
    // 只回 文件:行号:片段，上限截断明示，省上下文。Pi 不必逐文件翻。
    public static class SourceSearch
    {
        public static string Search(string dir, string query, int limit)
        {
            if (string.IsNullOrWhiteSpace(query))
                throw new TiaException("搜索词为空。", "给一个变量名/块名/关键词。",
                    ErrorCodes.InvalidParams);
            if (!Directory.Exists(dir))
                throw new TiaException("导出目录不存在: " + dir,
                    "先调 export_all。", ErrorCodes.NotFound);
            if (limit <= 0) limit = Config.DefaultSearchResults;
            if (limit > Config.MaxSearchResults) limit = Config.MaxSearchResults;
            var hits = new List<string>();
            int total = 0;
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                string rel = Manifest.Relative(dir, f);
                if (Manifest.IsExcluded(rel)) continue;
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext != ".s7dcl" && ext != ".s7res" && ext != ".xml" &&
                    ext != ".json" && ext != ".js" && ext != ".md" && ext != ".awl") continue;
                string[] lines;
                try { lines = File.ReadAllLines(f); } catch { continue; }
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    total++;
                    if (hits.Count < limit)
                    {
                        string snippet = lines[i].Trim();
                        if (snippet.Length > 160) snippet = snippet.Substring(0, 160) + "…";
                        hits.Add(rel + ":" + (i + 1) + ": " + snippet);
                    }
                }
            }
            var sb = new StringBuilder();
            sb.Append("命中 " + total + " 处");
            if (total > hits.Count) sb.Append("，只显示前 " + hits.Count + " 处，缩小搜索词或加大 limit");
            foreach (string h in hits) sb.Append("\n").Append(h);
            if (total == 0) sb.Append("\n换个词，或确认已 export_all 且程序已读全部。");
            return Envelope.Ok("search \"" + query + "\"", sb.ToString());
        }
    }
}
