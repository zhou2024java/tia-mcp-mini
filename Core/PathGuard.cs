using System;
using System.IO;

namespace Zdtx.Core
{
    // 路径白名单：项目与导出目录必须在工作目录内（TIA_MCP_WORKDIR），
    // 防 agent 误操作工作目录外的正式项目。联调用副本项目放工作目录里。
    public static class PathGuard
    {
        public static string RequireInsideWorkDir(string path, string what)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new TiaException(what + " 路径为空。", "传入工作目录内的路径。",
                    ErrorCodes.InvalidParams);
            string full = Path.GetFullPath(path);
            string root = Config.WorkDir.TrimEnd(Path.DirectorySeparatorChar) +
                          Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(full, Config.WorkDir, StringComparison.OrdinalIgnoreCase))
                throw new TiaException(what + " 不在工作目录内: " + full,
                    "把项目副本放进 " + Config.WorkDir +
                    "，或用环境变量 TIA_MCP_WORKDIR 改工作目录后重启本服务器。",
                    ErrorCodes.InvalidParams);
            return full;
        }

        // 导出/导入目录禁止等于工作目录根：export 同步会删陈旧文件，
        // 指到根目录等于拿整个工作目录当导出树清扫，绝不允许。
        public static string RequireExportDir(string path, string what = "导出目录")
        {
            string full = RequireInsideWorkDir(path, what);
            if (string.Equals(full.TrimEnd(Path.DirectorySeparatorChar),
                    Config.WorkDir.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                throw new TiaException(what + " 不能等于工作目录根: " + full,
                    "用工作目录下的子目录，如 " +
                    Path.Combine(Config.WorkDir, "tia-export") + "。",
                    ErrorCodes.InvalidParams);
            return full;
        }

        public static string RequireProjectFile(string path)
        {
            string full = RequireInsideWorkDir(path, "项目");
            if (!File.Exists(full))
                throw new TiaException("项目文件不存在: " + full,
                    "确认 .ap21 路径，或先在博途里打开项目再 connect 不带路径。",
                    ErrorCodes.NotFound);
            if (!full.EndsWith(".ap21", StringComparison.OrdinalIgnoreCase))
                throw new TiaException("不是 V21 项目文件（.ap21）: " + full,
                    "本工具只支持博途 V21。", ErrorCodes.InvalidParams);
            return full;
        }

        // 安全文件名：块名含非法字符时替换，避免导出中断。
        public static string SafeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "unnamed";
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.Trim();
        }
    }
}
