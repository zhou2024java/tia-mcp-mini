using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using Zdtx.Core;

namespace Zdtx.Mcp
{
    // 手写极简 MCP（JSON-RPC 2.0 over stdio，一行一条消息）。
    // 只实现 initialize / notifications/* / tools/list / tools/call / ping。
    // 工具错误用 isError=true 回给模型（带下一步），协议错误才用 JSON-RPC error。
    public sealed class StdioServer
    {
        private const int MaxLineLength = 1024 * 1024; // 防异常大行撑爆内存
        private readonly ToolRegistry _tools;
        private readonly JavaScriptSerializer _json =
            new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private volatile bool _stopping;

        public StdioServer(ToolRegistry tools) { _tools = tools; }
        public void Stop() => _stopping = true;

        public void Run()
        {
            string line;
            while (!_stopping && (line = Console.In.ReadLine()) != null)
            {
                if (line.Trim().Length == 0) continue;
                if (line.Length > MaxLineLength)
                {
                    Log.Warn("收到超长行 " + line.Length + " 字符，已丢弃。");
                    continue;
                }
                Dictionary<string, object> req;
                try { req = _json.Deserialize<Dictionary<string, object>>(line); }
                catch (Exception ex)
                {
                    Log.Warn("bad json: " + ex.Message);
                    Error(null, -32700, "parse error");
                    continue;
                }
                Handle(req);
            }
            Log.Info("stdin 关闭，退出。");
        }

        private void Handle(Dictionary<string, object> req)
        {
            object id = req.ContainsKey("id") ? req["id"] : null;
            string method = req.ContainsKey("method") ? req["method"] as string : null;
            var parms = req.ContainsKey("params") ? req["params"] as Dictionary<string, object> : null;
            try
            {
                switch (method)
                {
                    case "initialize":
                        // 协议版本协商：回客户端请求的版本，没有就用已知稳定版。
                        string clientVer = parms != null && parms.ContainsKey("protocolVersion")
                            ? parms["protocolVersion"] as string : null;
                        Reply(id, new Dictionary<string, object>
                        {
                            ["protocolVersion"] = clientVer ?? "2024-11-05",
                            ["capabilities"] = new Dictionary<string, object>
                                { ["tools"] = new Dictionary<string, object>() },
                            ["serverInfo"] = new Dictionary<string, object>
                                { ["name"] = "tia-mcp-mini", ["version"] = Config.Version },
                            ["instructions"] =
                                "博途 V21 极简 MCP。先 connect，再 export_all 读全部到本地文件夹，" +
                                "读 index.md 地图后按需读文件；改完 import_changed。永不下载到 PLC。"
                        });
                        break;
                    case "ping":
                        Reply(id, new Dictionary<string, object>());
                        break;
                    case "tools/list":
                        Reply(id, new Dictionary<string, object> { ["tools"] = _tools.List() });
                        break;
                    case "tools/call":
                        string name = parms != null && parms.ContainsKey("name")
                            ? parms["name"] as string : null;
                        var args = parms != null && parms.ContainsKey("arguments")
                            ? parms["arguments"] as Dictionary<string, object> : null;
                        try
                        {
                            string text = _tools.Call(name, args);
                            Reply(id, ToolResult(text, false));
                        }
                        catch (Exception ex)
                        {
                            // 工具错误回给模型自己纠正，不当协议错误断连。
                            Log.Warn("tool " + name + " failed: " + ex.Message);
                            Reply(id, ToolResult(Envelope.Fail(ex), true));
                        }
                        break;
                    default:
                        if (method != null && method.StartsWith("notifications/")) break;
                        if (id != null) Error(id, -32601, "method not found: " + method);
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Error("handle " + method + ": " + ex.Message);
                if (id != null) Error(id, -32603, ex.Message);
            }
        }

        private static Dictionary<string, object> ToolResult(string text, bool isError) =>
            new Dictionary<string, object>
            {
                ["content"] = new object[]
                {
                    new Dictionary<string, object> { ["type"] = "text", ["text"] = text }
                },
                ["isError"] = isError
            };

        private void Reply(object id, object result)
        {
            Console.Out.WriteLine(_json.Serialize(new Dictionary<string, object>
                { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }));
            Console.Out.Flush();
        }

        private void Error(object id, int code, string message)
        {
            Console.Out.WriteLine(_json.Serialize(new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0", ["id"] = id,
                ["error"] = new Dictionary<string, object>
                    { ["code"] = code, ["message"] = message }
            }));
            Console.Out.Flush();
        }
    }
}
