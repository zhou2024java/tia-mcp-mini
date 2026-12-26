using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace Zdtx.Core
{
    // .tia-manifest.json：导出时记录每文件 SHA-256，import_changed 靠它算改动，
    // 只导改过的文件，不全量重导。哈希不含时间戳，内容没变就不误报。
    public static class Manifest
    {
        public const string FileName = ".tia-manifest.json";
        private static readonly JavaScriptSerializer Json =
            new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public static string HashFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        public static Dictionary<string, string> Scan(string dir)
        {
            var map = new Dictionary<string, string>();
            if (!Directory.Exists(dir)) return map;
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                string rel = Relative(dir, f);
                if (rel == FileName || rel == ".tia-audit.log" || rel == "index.md" ||
                    rel.StartsWith(".base/") || rel == ".tia-meta.json") continue;
                map[rel] = HashFile(f);
            }
            return map;
        }

        public static void Save(string dir, Dictionary<string, string> map)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, FileName), Json.Serialize(map), Encoding.UTF8);
        }

        public static Dictionary<string, string> Load(string dir)
        {
            string p = Path.Combine(dir, FileName);
            if (!File.Exists(p))
                throw new TiaException("找不到 " + FileName + "，无法判断改了哪些文件。",
                    "先调 export_all 导出一次，再改文件。");
            return Json.Deserialize<Dictionary<string, string>>(File.ReadAllText(p, Encoding.UTF8));
        }

        // 返回 (改动或新增, 删除) 两个相对路径清单，均排序保证输出稳定。
        public static Tuple<List<string>, List<string>> Diff(string dir)
        {
            var before = Load(dir);
            var now = Scan(dir);
            var changed = new List<string>();
            var deleted = new List<string>();
            foreach (var kv in now)
            {
                string old;
                if (!before.TryGetValue(kv.Key, out old) || old != kv.Value) changed.Add(kv.Key);
            }
            foreach (var kv in before)
                if (!now.ContainsKey(kv.Key)) deleted.Add(kv.Key);
            changed.Sort(); deleted.Sort();
            return Tuple.Create(changed, deleted);
        }

        // .tia-meta.json：文件 -> "设备|类型|组路径|语言|安全" 映射（学 rickgaiser manifest）。
        // import 按映射找回原设备/组，不按文件名猜；同名块靠目录+映射区分。
        public const string MetaName = ".tia-meta.json";
        public static void SaveMeta(string dir, Dictionary<string, string> meta) =>
            File.WriteAllText(Path.Combine(dir, MetaName), Json.Serialize(meta), Encoding.UTF8);
        public static Dictionary<string, string> LoadMeta(string dir)
        {
            string p = Path.Combine(dir, MetaName);
            if (!File.Exists(p)) return new Dictionary<string, string>();
            try { return Json.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(p, Encoding.UTF8)) ?? new Dictionary<string, string>(); }
            catch { return new Dictionary<string, string>(); }
        }

        public static string Relative(string dir, string path) =>
            Path.GetFullPath(path).Substring(Path.GetFullPath(dir).TrimEnd('\\').Length + 1)
                .Replace('\\', '/');
    }
}
