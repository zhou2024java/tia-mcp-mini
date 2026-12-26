using System;

namespace Zdtx.Core
{
    // 长操作进度（MCP notifications/progress）：客户端给了 progressToken 才发，
    // StdioServer 注入发送器，业务层只报阶段名。节流在发送器里做。
    public static class Progress
    {
        public static Action<string> Sink;
        public static void Report(string stage)
        {
            try { Sink?.Invoke(stage); } catch { }
        }
    }
}
