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
    // .tia-meta.json：文件 -> "设备|类型|组路径|语言|安全|软件单元" 映射，
    // key 必须是真实相对路径，import 按映射找回原设备/组/单元，不按文件名猜。
    // 两份文件都原子写（临时文件+替换），损坏一律报错停手，绝不静默当空处理：
    // manifest 坏了还继续 = 把全部文件当改动或把改动全吞，都是事故。
    public static class Manifest
    {
        public const string FileName = ".tia-manifest.json";
        public const string MetaName = ".tia-meta.json";
        private static readonly JavaScriptSerializer Json =
            new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public static string HashFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        // 不进 manifest 的路径：任一段以点开头的目录/文件（.backups/.staging/
        // .base 及一切点目录）、生成物 index.md/xref.md、审计日志与两份 json 本身。
        public static bool IsExcluded(string rel)
        {
            if (rel == FileName || rel == MetaName || rel == ".tia-audit.log" ||
                rel == "index.md" || rel == "xref.md") return true;
            foreach (string seg in rel.Split('/'))
                if (seg.StartsWith(".")) return true;
            return false;
        }

        public static Dictionary<string, string> Scan(string dir)
        {
            var map = new Dictionary<string, string>();
            if (!Directory.Exists(dir)) return map;
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                string rel = Relative(dir, f);
                if (IsExcluded(rel)) continue;
                map[rel] = HashFile(f);
            }
            return map;
        }

        // 原子写：同目录临时文件写完再替换，崩在半路不留半截 manifest。
        public static void AtomicWrite(string path, string content)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            Directory.CreateDirectory(dir);
            string tmp = Path.Combine(dir, ".tmp-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllText(tmp, content, Encoding.UTF8);
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        public static void Save(string dir, Dictionary<string, string> map)
        {
            Directory.CreateDirectory(dir);
            AtomicWrite(Path.Combine(dir, FileName), Json.Serialize(map));
        }

        public static bool Exists(string dir) =>
            File.Exists(Path.Combine(dir, FileName));

        public static Dictionary<string, string> Load(string dir)
        {
            string p = Path.Combine(dir, FileName);
            if (!File.Exists(p))
                throw new TiaException("找不到 " + FileName + "，无法判断改了哪些文件。",
                    "先调 export_all 导出一次，再改文件。", ErrorCodes.NotFound);
            return Parse(p, FileName);
        }

        public static void SaveMeta(string dir, Dictionary<string, string> meta) =>
            AtomicWrite(Path.Combine(dir, MetaName), Json.Serialize(meta));

        public static Dictionary<string, string> LoadMeta(string dir)
        {
            string p = Path.Combine(dir, MetaName);
            if (!File.Exists(p)) return new Dictionary<string, string>();
            return Parse(p, MetaName);
        }

        private static Dictionary<string, string> Parse(string path, string name)
        {
            try
            {
                var map = Json.Deserialize<Dictionary<string, string>>(
                    File.ReadAllText(path, Encoding.UTF8));
                if (map == null) throw new InvalidDataException("内容为空");
                return map;
            }
            catch (Exception ex)
            {
                throw new TiaException(name + " 已损坏，停手不继续: " +
                    Text.Truncate(ex.Message, 200),
                    "把损坏的 " + name + " 改名留底后重新 export_all；" +
                    "不要手改它凑数，改动判断会失真。",
                    ErrorCodes.InvalidState);
            }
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

        public static string Relative(string dir, string path) =>
            Path.GetFullPath(path).Substring(
                Path.GetFullPath(dir).TrimEnd('\\', '/').Length + 1)
                .Replace('\\', '/');
    }
}
