using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace Zdtx.Mcp
{
    // 手写极简 MCP（JSON-RPC 2.0 over stdio，一行一条消息）。
    // 只实现 initialize / notifications/initialized / tools/list / tools/call / ping。
    // 不引大框架，方便看懂和改。协议细节以 Pi 实测为准，未在真机验证。
    public sealed class StdioServer
    {
        private readonly ToolRegistry _tools;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public StdioServer(ToolRegistry tools) { _tools = tools; }

        public void Run()
        {
            string line;
            while ((line = Console.In.ReadLine()) != null)
            {
                if (line.Trim().Length == 0) continue;
                Dictionary<string, object> req;
                try { req = _json.Deserialize<Dictionary<string, object>>(line); }
                catch (Exception ex) { Console.Error.WriteLine("[tia-mcp-mini] bad json: " + ex.Message); continue; }
                Handle(req);
            }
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
                        Reply(id, new Dictionary<string, object>
                        {
                            ["protocolVersion"] = "2024-11-05",
                            ["capabilities"] = new Dictionary<string, object>
                                { ["tools"] = new Dictionary<string, object>() },
                            ["serverInfo"] = new Dictionary<string, object>
                                { ["name"] = "tia-mcp-mini", ["version"] = "0.1.0" }
                        });
                        break;
                    case "notifications/initialized":
                    case "notifications/cancelled":
                        break; // 通知不回复
                    case "ping":
                        Reply(id, new Dictionary<string, object>());
                        break;
                    case "tools/list":
                        Reply(id, new Dictionary<string, object> { ["tools"] = _tools.List() });
                        break;
                    case "tools/call":
                        string name = parms != null && parms.ContainsKey("name") ? parms["name"] as string : null;
                        var args = parms != null && parms.ContainsKey("arguments")
                            ? parms["arguments"] as Dictionary<string, object> : null;
                        string text = _tools.Call(name, args ?? new Dictionary<string, object>());
                        Reply(id, new Dictionary<string, object>
                        {
                            ["content"] = new object[]
                            {
                                new Dictionary<string, object> { ["type"] = "text", ["text"] = text }
                            },
                            ["isError"] = false
                        });
                        break;
                    default:
                        if (id != null) Error(id, -32601, "method not found: " + method);
                        break;
                }
            }
            catch (Exception ex)
            {
                if (id != null) Error(id, -32603, ex.Message);
            }
        }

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
                ["error"] = new Dictionary<string, object> { ["code"] = code, ["message"] = message }
            }));
            Console.Out.Flush();
        }
    }
}
