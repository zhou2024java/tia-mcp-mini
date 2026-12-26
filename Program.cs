using System;
using System.Text;
using Zdtx.Core;
using Zdtx.Mcp;
using Zdtx.Tia;

namespace Zdtx
{
    // 入口：MCP stdio 服务器。Pi 在本地以子进程方式启动本程序，
    // 通过 stdin/stdout 收发 JSON-RPC。日志只能写 stderr，不能污染 stdout。
    // 用法: tia-mcp-mini [--selftest|--version|--help]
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
                    case "--help":
                        Console.Error.WriteLine(
                            "tia-mcp-mini " + Config.Version + " — 博途 V21 极简 MCP（stdio）\n" +
                            "环境变量: TIA_MCP_WORKDIR 工作目录 / TIA_MCP_EXPORT_DIR 导出目录 / " +
                            "TIA_MCP_TIMEOUT 超时秒 / TIA_V21_PUBLICAPI Openness 目录 / TIA_MCP_VERBOSE=1 调试日志");
                        return 0;
                }
            }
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
