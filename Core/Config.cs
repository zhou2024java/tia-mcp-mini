using System;
using System.IO;

namespace Zdtx.Core
{
    // 零配置默认：不设任何环境变量就能跑。环境变量只是可选覆盖。
    public static class Config
    {
        public const string Version = "0.4.0";

        // 默认工作目录 = exe 旁边的 tia-work，自动建。AI 从哪个目录启动
        // 本程序都不影响。环境变量只是可选覆盖，不设也能跑。
        public static string WorkDir
        {
            get
            {
                string env = Env("TIA_MCP_WORKDIR");
                if (env != null) return Path.GetFullPath(env);
                string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(exeDir, "tia-work");
            }
        }

        public static string DefaultExportDir =>
            Env("TIA_MCP_EXPORT_DIR") ?? Path.Combine(WorkDir, "tia-export");

        // 单次工具调用超时（秒）。connect 含等用户点授权弹窗，默认给足 180 秒。
        public static int TimeoutSeconds => IntEnv("TIA_MCP_TIMEOUT", 180, 10, 3600);

        // compile 只回前 N 条错误，详情落文件，省上下文。
        public static int MaxCompileItems => IntEnv("TIA_MCP_MAX_COMPILE_ITEMS", 10, 1, 100);

        // 备份保留份数。
        public static int BackupKeep => IntEnv("TIA_MCP_BACKUP_KEEP", 5, 1, 50);

        // 只读模式：服务端拦截 import_changed（学 BetterTIA/Czarnak 默认只读）。
        // 隐藏工具不是保护，执行层拦截才是。
        public static bool ReadOnly => IsTrue(Env("TIA_MCP_READ_ONLY"));

        // true/1 都认（大小写不敏感），其余一律 false，不猜。
        public static bool IsTrue(string v) =>
            v != null && (v == "1" ||
                string.Equals(v, "true", StringComparison.OrdinalIgnoreCase));

        // search 默认回 20 处，limit 再大也钳到上限，防撑爆上下文。
        public const int DefaultSearchResults = 20;
        public static int MaxSearchResults => IntEnv("TIA_MCP_MAX_SEARCH", 50, 1, 100);

        public static bool Verbose => IsTrue(Env("TIA_MCP_VERBOSE"));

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
