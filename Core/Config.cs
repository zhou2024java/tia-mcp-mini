using System;
using System.IO;

namespace Zdtx.Core
{
    // 全部配置走环境变量，不写配置文件：Pi 的 mcp.json 里就能传，改配置不改代码。
    public static class Config
    {
        public const string Version = "0.2.0";

        public static string WorkDir =>
            Path.GetFullPath(Env("TIA_MCP_WORKDIR") ?? Directory.GetCurrentDirectory());

        public static string DefaultExportDir =>
            Env("TIA_MCP_EXPORT_DIR") ?? Path.Combine(WorkDir, "tia-export");

        // 单次工具调用超时（秒）。connect 含等用户点授权弹窗，默认给足 180 秒。
        public static int TimeoutSeconds => IntEnv("TIA_MCP_TIMEOUT", 180, 10, 3600);

        // compile 只回前 N 条错误，详情落文件，省上下文。
        public static int MaxCompileItems => IntEnv("TIA_MCP_MAX_COMPILE_ITEMS", 10, 1, 100);

        // 备份保留份数。
        public static int BackupKeep => IntEnv("TIA_MCP_BACKUP_KEEP", 5, 1, 50);

        public static bool Verbose => Env("TIA_MCP_VERBOSE") == "1";

        private static string Env(string name)
        {
            var v = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        }

        private static int IntEnv(string name, int fallback, int min, int max)
        {
            int v;
            if (!int.TryParse(Env(name), out v)) return fallback;
            return Math.Max(min, Math.Min(max, v));
        }
    }
}
