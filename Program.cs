using System;
using Zdtx.Mcp;
using Zdtx.Tia;

namespace Zdtx
{
    // 入口：MCP stdio 服务器。Pi 在本地以子进程方式启动本程序，
    // 通过 stdin/stdout 收发 JSON-RPC。日志只能写 stderr，不能污染 stdout。
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.Error.WriteLine("[tia-mcp-mini] minimal TIA Portal V21 MCP server starting");
            var tia = new TiaSession();
            var tools = new ToolRegistry(tia);
            new StdioServer(tools).Run();
            return 0;
        }
    }
}
