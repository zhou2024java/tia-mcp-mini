using System;
using System.IO;

namespace Zdtx.Core
{
    // 日志只写 stderr（stdout 是 MCP 协议通道，污染即断连）。
    // 写操作另落审计日志文件，事后能查 AI 改了什么。
    public static class Log
    {
        private static readonly object Gate = new object();

        public static void Info(string msg) => Write("info", msg);
        public static void Warn(string msg) => Write("warn", msg);
        public static void Error(string msg) => Write("error", msg);
        public static void Debug(string msg) { if (Config.Verbose) Write("debug", msg); }

        private static void Write(string level, string msg)
        {
            lock (Gate)
                Console.Error.WriteLine("[tia-mcp-mini " + DateTime.Now.ToString("HH:mm:ss") +
                    " " + level + "] " + msg);
        }

        // 审计：追加到导出目录 .tia-audit.log，一行一条 JSON 风格记录。
        public static void Audit(string dir, string action, string detail)
        {
            try
            {
                Directory.CreateDirectory(dir);
                lock (Gate)
                    // JSONL 审计（学 Czarnak/BetterTIA，含 dryRun 与拒绝记录）。
                    string esc = detail.Replace("\\", "\\\\").Replace("\"", "\\\"")
                        .Replace("\r", " ").Replace("\n", " ");
                    File.AppendAllText(Path.Combine(dir, ".tia-audit.log"),
                        "{\"ts\":\"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                        "\",\"action\":\"" + action + "\",\"detail\":\"" + esc +
                        "\"}" + Environment.NewLine);
            }
            catch (Exception ex) { Warn("审计日志写入失败: " + ex.Message); }
        }
    }
}
