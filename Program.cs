using System;
using System.IO;
using System.Text;
using Zdtx.Core;
using Zdtx.Mcp;
using Zdtx.Tia;

namespace Zdtx
{
    // 入口：MCP stdio 服务器。Pi 在本地以子进程方式启动本程序，
    // 通过 stdin/stdout 收发 JSON-RPC。日志只能写 stderr，不能污染 stdout。
    // 用法: 双击 = 一键准备（找博途/建目录/打印配置）；
    // AI 以子进程启动（stdin 是管道）= MCP 服务器。--setup 同双击。
    internal static class Program
    {
        private static int Main(string[] args)
        {
            // stdio 与控制台统一 UTF-8（无 BOM），中文路径/块名不乱码。
            try
            {
                Console.InputEncoding = new UTF8Encoding(false);
                Console.OutputEncoding = new UTF8Encoding(false);
            }
            catch { /* 无控制台时忽略，StdioServer 自带 UTF-8 流 */ }
            if (args.Length > 0)
            {
                switch (args[0])
                {
                    case "--version":
                        Console.Error.WriteLine("tia-mcp-mini " + Config.Version);
                        return 0;
                    case "--selftest":
                        return SelfTest.Run();
                    case "--setup":
                        return Setup.Run(pause: false);
                    case "--help":
                        Console.Error.WriteLine(
                            "tia-mcp-mini " + Config.Version + " — 博途 V21 极简 MCP\n" +
                            "双击本程序：一键准备并打印要粘给 AI 的配置。\n" +
                            "AI 启动本程序：自动进入 MCP 服务器模式，无需任何环境变量。");
                        return 0;
                }
            }
            // 双击运行（stdin 是控制台而非管道）= 一键准备，不进服务器模式。
            if (!Console.IsInputRedirected) return Setup.Run(pause: true);
            try { Directory.CreateDirectory(Config.WorkDir); } catch { }
            Log.Info("tia-mcp-mini " + Config.Version + " starting, workdir=" + Config.WorkDir);
            using (var tia = new TiaSession())
            {
                var server = new StdioServer(new ToolRegistry(tia));
                Console.CancelKeyPress += (s, e) =>
                {
                    e.Cancel = true;
                    Log.Info("收到 Ctrl+C，优雅退出…");
                    server.Stop();
                };
                server.Run();
            }
            return 0;
        }
    }
}
