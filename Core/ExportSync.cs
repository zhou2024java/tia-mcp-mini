using System;
using System.Collections.Generic;
using System.IO;

namespace Zdtx.Core
{
    // export 暂存区 -> 导出目录的同步（学 rickgaiser 增量同步，并补陈旧清理）：
    // 只同步变化文件；旧树里本次没导出的文件是陈旧文件，同步删除，
    // 否则 Pi 会读到项目里已删的块。用户改过未导入的陈旧文件不直接删：
    // 副本保留到 .backups/stale-<时间>/ 并列出警告。点目录与生成物不动。
    public static class ExportSync
    {
        public sealed class Result
        {
            public int Changed;
            public readonly List<string> DeletedStale = new List<string>();
            public readonly List<string> PreservedEdited = new List<string>();
            public string PreservedDir;
        }

        public static Result Sync(string staging, string dir,
            ICollection<string> userEdited)
        {
            var result = new Result();
            var staged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in Directory.GetFiles(staging, "*",
                         SearchOption.AllDirectories))
            {
                string rel = Manifest.Relative(staging, f);
                staged.Add(rel);
                string dst = Path.Combine(dir,
                    rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (File.Exists(dst) &&
                    Manifest.HashFile(dst) == Manifest.HashFile(f)) continue;
                File.Copy(f, dst, true);
                result.Changed++;
            }

            // 陈旧清理：导出树里不在暂存区、且不属于排除清单的文件。
            var edited = userEdited == null
                ? new HashSet<string>()
                : new HashSet<string>(userEdited, StringComparer.OrdinalIgnoreCase);
            foreach (string f in Directory.GetFiles(dir, "*",
                         SearchOption.AllDirectories))
            {
                string rel = Manifest.Relative(dir, f);
                if (Manifest.IsExcluded(rel) || staged.Contains(rel)) continue;
                if (edited.Contains(rel))
                {
                    if (result.PreservedDir == null)
                        result.PreservedDir = Path.Combine(dir, ".backups",
                            "stale-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                    string keep = Path.Combine(result.PreservedDir,
                        rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(keep));
                    File.Copy(f, keep, true);
                    result.PreservedEdited.Add(rel);
                }
                File.Delete(f);
                result.DeletedStale.Add(rel);
            }
            PruneEmptyDirs(dir);
            return result;
        }

        private static void PruneEmptyDirs(string dir)
        {
            foreach (string sub in Directory.GetDirectories(dir, "*",
                         SearchOption.AllDirectories))
            {
                string rel = Manifest.Relative(dir, sub);
                bool dot = false;
                foreach (string seg in rel.Split('/'))
                    if (seg.StartsWith(".")) { dot = true; break; }
                if (dot) continue;
                try
                {
                    if (Directory.GetFileSystemEntries(sub).Length == 0)
                        Directory.Delete(sub);
                }
                catch { /* 非空或被占用就留着 */ }
            }
        }
    }
}
